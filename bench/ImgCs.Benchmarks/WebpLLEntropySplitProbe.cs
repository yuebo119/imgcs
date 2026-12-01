// WebP 无损熵段子段拆分归因（2026-11-28）。
//
// 目的：熵段（主图熵解码与像素拷贝）占 WebP-lossless dec 78%（PhotoLike 判定语料），
// 第 57 轮只优化了其中的 LZ77 复制子段（UiLow 1.17×），符号读取与拷贝的当前权重
// 未经拆分验证。本探针经生产开关 Vp8lDecoder.ProfileEntropySplit 把主循环拆成
// Huffman 符号读取 / LZ77 拷贝 / 其余三段累计，与 JPEG 熵段（BL-76）、GIF LZW 段
// （BL-75）、VP8 布尔熵段（BL-79）的子段拆分同形态。
//
// 用法：--kernel webp-ll-entropy-split <WebP-lossless 流路径>
using System.Diagnostics;

namespace ImgCs.Benchmarks;

internal static class WebpLLEntropySplitProbe
{
    public static int Run(string? streamPath)
    {
        if (streamPath is null || !File.Exists(streamPath))
        {
            Console.WriteLine("用法：--kernel webp-ll-entropy-split <WebP-lossless 流路径>");
            return 1;
        }

        var bytes = File.ReadAllBytes(streamPath);
        var info = default(ImgCs.ImageInfo);
        if (!ImgCs.ImageCodec.TryReadInfo(bytes, out info, out var infoError, DecodeOptions.Default))
        {
            Console.WriteLine($"读取信息失败：{infoError}");
            return 1;
        }

        var destination = new byte[info.Width * info.Height * 4];
        var stride = info.Width * 4;

        // 热态 24 轮（不开插桩），确认整链耗时与矩阵口径一致
        var best = double.MaxValue;
        for (var i = 0; i < 24; i++)
        {
            var watch = Stopwatch.StartNew();
            if (!ImgCs.ImageCodec.TryDecodeInto(bytes, destination, stride, out _, out var decodeError, DecodeOptions.Default))
            {
                Console.WriteLine($"解码失败：{decodeError}");
                return 1;
            }
            watch.Stop();
            if (i >= 18 && watch.Elapsed.TotalMilliseconds < best) best = watch.Elapsed.TotalMilliseconds;
        }

        // 归因：开插桩跑一次，读三段累计
        ImgCs.Codecs.Webp.Vp8lDecoder.ProfileEntropySplit = true;
        ImgCs.Codecs.Webp.Vp8lDecoder.LastEntropySplit = default;
        ImgCs.Codecs.Webp.Vp8lDecoder.EntropyInsertCacheMs = 0;
        ImgCs.Codecs.Webp.Vp8lDecoder.LastPhaseMs = default;
        if (!ImgCs.ImageCodec.TryDecodeInto(bytes, destination, stride, out _, out _, DecodeOptions.Default))
        {
            Console.WriteLine("插桩解码失败");
            return 1;
        }
        ImgCs.Codecs.Webp.Vp8lDecoder.ProfileEntropySplit = false;
        var s = ImgCs.Codecs.Webp.Vp8lDecoder.LastEntropySplit;
        var sum = s.SymbolMs + s.CopyMs + s.RestMs;
        var cacheMs = ImgCs.Codecs.Webp.Vp8lDecoder.EntropyInsertCacheMs;
        var entropy = ImgCs.Codecs.Webp.Vp8lDecoder.LastPhaseMs.EntropyMs;

        Console.WriteLine(
            $"{Path.GetFileName(streamPath),-44} 热态 {best,7:F2} ms | 熵段 {entropy,7:F2} | "
            + $"符号 {s.SymbolMs,7:F2}（{s.SymbolMs * 100 / sum,4:F1}%）| 拷贝 {s.CopyMs,7:F2}（{s.CopyMs * 100 / sum,4:F1}%）| "
            + $"其余 {s.RestMs,7:F2}（{s.RestMs * 100 / sum,4:F1}%）| 三段和 {sum,7:F2}"
            + $" | InsertCache {cacheMs,6:F2}（{cacheMs * 100 / Math.Max(s.RestMs, 0.001),4:F1}% of 其余）");

        return 0;
    }
}
