// 不可压缩检测判据验证（2026-11-22）。
//
// 目的：在为 TIFF/PNG 编码接入「不可压缩内容走 NoCompression」的自适应路径之前，
// 用实测确认三件事：
//   1. NoCompression 往返一致（无损），且产物能被标准 zlib 解回原字节；
//   2. 候选判据（Fastest 压小样本的压缩率）在五类语料上有足够分离度；
//   3. 各语料 NoCompression 与 Optimal 的体积比，确认只在「Optimal 同样放弃压缩」时切换。
//
// 判据形态：先压 4 KB 快筛；若显示不可压缩，再压 8×32 KB 确认（白噪才会付这段成本）。
// 用法：--kernel deflate-gate
using System.Diagnostics;
using System.IO.Compression;
using ImgCs.TestKit;

namespace ImgCs.Benchmarks;

internal static class DeflateGateProbe
{
    public static int Run()
    {
        const int width = 1920;
        const int height = 1080;
        Console.WriteLine("语料          raw B   Optimal  NoComp   比值 | 快筛4K 确认8x32K | 往返 体积比");
        foreach (var profile in new[] { TestCorpusProfile.WhiteNoise, TestCorpusProfile.PhotoLike, TestCorpusProfile.UiLowEntropy, TestCorpusProfile.Gradient, TestCorpusProfile.TextLike })
        {
            var rgba = TestCorpus.Build(profile, width, height, 0xBEEF);
            var rgb = new byte[width * height * 3];
            for (var i = 0; i < width * height; i++)
            {
                rgb[i * 3] = rgba[i * 4];
                rgb[i * 3 + 1] = rgba[i * 4 + 1];
                rgb[i * 3 + 2] = rgba[i * 4 + 2];
            }

            var optimalMs = TimeOf(rgb, CompressionLevel.Optimal, out var optimalSize);
            var noneMs = TimeOf(rgb, CompressionLevel.NoCompression, out var noneSize);

            // 快筛：单块 4 KB
            var quickRate = FastestRate(rgb, 0, 4096);
            // 确认：8 块 × 32 KB 均匀采样
            var confirmRates = new double[8];
            for (var i = 0; i < 8; i++)
            {
                var offset = (int)((long)i * (rgb.Length - 32768) / 8);
                confirmRates[i] = FastestRate(rgb, offset, 32768);
            }

            var minRate = 1.0;
            foreach (var r in confirmRates) minRate = Math.Min(minRate, r);
            var gate = quickRate >= 0.95 && minRate >= 0.95;

            // 生产路径的 raw 由 PixelOps.RgbaToRgb 生成，探针手写循环只是等价替代：
            // 两者不一致会让判据在生产上看到不同的熵分布
            var viaPixelOps = new byte[rgb.Length];
            ImgCs.Core.Pixels.PixelOps.RgbaToRgb(rgba, width * 4, viaPixelOps, width * 3, width, height);
            var sameRaw = viaPixelOps.AsSpan().SequenceEqual(rgb);
            var pixelOpsRate = FastestRate(viaPixelOps, 0, 4096);

            var roundTrip = RoundTrip(rgb, CompressionLevel.NoCompression);
            Console.WriteLine(
                $"{profile,-13} {rgb.Length,8} {optimalMs,8:F2} {noneMs,6:F2} {optimalMs / noneMs,6:F1}x | " +
                $"{quickRate,6:F3} {minRate,8:F3} | {(roundTrip ? "一致" : "失败")} {noneSize * 1.0 / optimalSize,6:F3} 判定={(gate ? "NoCompression" : "Optimal")} | raw一致={sameRaw} PixelOps快筛={pixelOpsRate:F3}");
        }

        return 0;
    }

    private static double TimeOf(byte[] raw, CompressionLevel level, out int size)
    {
        var best = double.MaxValue;
        size = 0;
        for (var i = 0; i < 3; i++)
        {
            var watch = Stopwatch.StartNew();
            var output = Compress(raw.AsSpan(), level);
            watch.Stop();
            if (watch.Elapsed.TotalMilliseconds < best)
            {
                best = watch.Elapsed.TotalMilliseconds;
                size = output.Length;
            }
        }

        return best;
    }

    /// <summary>用 Fastest 压一段样本，返回「压缩后 / 原始」比率（≥1 表示几乎压不动）。</summary>
    private static double FastestRate(byte[] raw, int offset, int length)
    {
        var packed = Compress(raw.AsSpan(offset, length), CompressionLevel.Fastest);
        return (double)packed.Length / length;
    }

    private static byte[] Compress(ReadOnlySpan<byte> raw, CompressionLevel level)
    {
        using var output = new MemoryStream(raw.Length / 2);
        using (var zlib = new ZLibStream(output, level, leaveOpen: true))
        {
            zlib.Write(raw);
        }

        return output.ToArray();
    }

    private static bool RoundTrip(byte[] raw, CompressionLevel level)
    {
        var packed = Compress(raw, level);
        using var input = new MemoryStream(packed);
        using var zlib = new ZLibStream(input, CompressionMode.Decompress);
        var restored = new byte[raw.Length];
        var read = 0;
        while (read < restored.Length)
        {
            var n = zlib.Read(restored, read, restored.Length - read);
            if (n == 0) break;
            read += n;
        }

        return read == raw.Length && restored.AsSpan().SequenceEqual(raw);
    }
}