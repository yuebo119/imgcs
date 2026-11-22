// zlib 档位在「不可压缩内容」上的行为探针（2026-11-22）。
//
// 事实：TIFF-deflate enc 的判定语料是 WhiteNoise（5 个语料里只有它落后，ratio 2.30），
// 两侧产物几乎相同（ours 6,222,846 B / ref 6,232,896 B），也就是都退化为 stored blocks，
// 却慢 2.3×（127.5 vs 55.4 ms）。其余四语料本库快 2–17×。
//
// 假设：BCL zlib 在「不可压缩」内容上仍有大量无效匹配搜索，级别越高代价越大，
// 而产出的 stored block 流与级别无关 —— 若成立，可按内容自适应降档，体积不变、耗时大降。
//
// 本探针在五类语料（RGBA→RGB 6.22 MB）上测 Optimal / Fastest / SmallestSize：
// 耗时、输出字节、输出哈希。判据 = 「字节不变」前提下是否有 ≥1.3× 收益。
// 用法：--kernel zlib-levels
using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using ImgCs.TestKit;

namespace ImgCs.Benchmarks;

internal static class ZlibLevelProbe
{
    public static int Run()
    {
        const int width = 1920;
        const int height = 1080;
        var levels = new[]
        {
            ("Optimal(6)", CompressionLevel.Optimal),
            ("Fastest(1)", CompressionLevel.Fastest),
            ("Smallest(9)", CompressionLevel.SmallestSize),
            ("NoComp(0)", CompressionLevel.NoCompression),
        };

        Console.WriteLine("语料           raw B   级别          ms      out B  sha8       对 Optimal");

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

            var baselineMs = 0.0;
            var baselineSize = 0;
            var baselineHash = string.Empty;
            foreach (var (name, level) in levels)
            {
                var ms = Measure(rgb, level, out var size, out var hash);
                if (baselineMs == 0)
                {
                    baselineMs = ms;
                    baselineSize = size;
                    baselineHash = hash;
                }

                var delta = hash == baselineHash ? "字节相同" : $"字节不同(Δ{size - baselineSize:+0;-0;0})";
                Console.WriteLine($"{profile,-14} {rgb.Length,10} {name,-12} {ms,9:F2} {size,10} {hash[..8],-10} {baselineMs / ms,6:F2}x {delta}");
            }
        }

        return 0;
    }

    private static double Measure(byte[] raw, CompressionLevel level, out int size, out string hash)
    {
        var best = double.MaxValue;
        size = 0;
        hash = string.Empty;
        for (var i = 0; i < 5; i++)
        {
            var watch = Stopwatch.StartNew();
            var output = Compress(raw, level);
            watch.Stop();
            if (watch.Elapsed.TotalMilliseconds < best)
            {
                best = watch.Elapsed.TotalMilliseconds;
                size = output.Length;
                hash = Convert.ToHexString(SHA256.HashData(output));
            }
        }

        return best;
    }

    private static (int size, string hash) Compute(byte[] raw, CompressionLevel level)
    {
        var output = Compress(raw, level);
        return (output.Length, Convert.ToHexString(SHA256.HashData(output)));
    }

    private static byte[] Compress(byte[] raw, CompressionLevel level)
    {
        using var output = new MemoryStream(raw.Length / 2);
        using (var zlib = new ZLibStream(output, level, leaveOpen: true))
        {
            zlib.Write(raw, 0, raw.Length);
        }

        return output.ToArray();
    }

    /// <summary>往返校验：解码结果须与原始逐字节一致。</summary>
    public static bool RoundTripCheck(byte[] raw, CompressionLevel level)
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