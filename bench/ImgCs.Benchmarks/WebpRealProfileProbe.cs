// 真实图 VP8L 段归因（2026-11-28 第七十九轮，用户裁决「引入新语料形态」）。
//
// 目的：external 观察批显示 WebP dec 真实图中位 1.42-1.45×（远超合成判定 1.19-1.25×），
// 其中 baby-lossless.png 576×576 达 3.205×（ours 22.86 对 ref 7.13）。本探针把指定 PNG
// 编码为 VP8L 后跑熵段/逆变换/循环外四段归因（复用 meta-split 插桩），定位真实图特有形态。
//
// 用法：--kernel webp-real-profile <png 路径>
using System.Diagnostics;

namespace ImgCs.Benchmarks;

internal static class WebpRealProfileProbe
{
    public static int Run(string? pngPath)
    {
        if (pngPath is null || !File.Exists(pngPath))
        {
            Console.WriteLine("用法：--kernel webp-real-profile <png 路径>");
            return 1;
        }

        var png = File.ReadAllBytes(pngPath);
        if (!ImgCs.ImageCodec.TryReadInfo(png, out var info, out var infoError))
        {
            Console.WriteLine($"读取信息失败：{infoError}");
            return 1;
        }

        var pixels = new byte[info.Width * info.Height * 4];
        if (!ImgCs.ImageCodec.TryDecodeInto(png, pixels, info.Width * 4, out _, out var decError))
        {
            Console.WriteLine($"PNG 解码失败：{decError}");
            return 1;
        }

        // 编码为 VP8L：用参照编码器（与 external 观察批同源，确保流形态与 3.205× 判定一致）
        var stream = ImageSharp(pixels, info.Width, info.Height, ReferenceEncoders.Webp(lossless: true));
        var written = stream.Length;

        Console.WriteLine($"{Path.GetFileName(pngPath)} {info.Width}x{info.Height} | VP8L 流 {written} B（参照编码）");

        // 同流两侧热态对比（排除 external quick 口径的 harness 放大）
        var refBest = double.MaxValue;
        for (var i = 0; i < 24; i++)
        {
            var watch = Stopwatch.StartNew();
            using var refImage = SixLabors.ImageSharp.Image.Load<SixLabors.ImageSharp.PixelFormats.Rgba32>(new MemoryStream(stream));
            var refPixels = new byte[refImage.Width * refImage.Height * 4];
            refImage.CopyPixelDataTo(refPixels);
            watch.Stop();
            if (i >= 18 && watch.Elapsed.TotalMilliseconds < refBest) refBest = watch.Elapsed.TotalMilliseconds;
        }

        var destination = new byte[info.Width * info.Height * 4];
        var stride = info.Width * 4;

        // 热态 24 轮（不开插桩）
        var best = double.MaxValue;
        for (var i = 0; i < 24; i++)
        {
            var watch = Stopwatch.StartNew();
            if (!ImgCs.ImageCodec.TryDecodeInto(stream, destination, stride, out _, out var decodeError))
            {
                Console.WriteLine($"解码失败：{decodeError}");
                return 1;
            }
            watch.Stop();
            if (i >= 18 && watch.Elapsed.TotalMilliseconds < best) best = watch.Elapsed.TotalMilliseconds;
        }

        Console.WriteLine($"  同流热态：ours {best,7:F2} ms | ref（ImageSharp）{refBest,7:F2} ms | 比值 {best / refBest:F3}x");

        // 归因：循环外 + 逆变换 + 主循环三段 + 符号分布
        ImgCs.Codecs.Webp.Vp8lDecoder.ResetMetaProfile();
        ImgCs.Codecs.Webp.Vp8lDecoder.ProfileMetaSplit = true;
        ImgCs.Codecs.Webp.Vp8lDecoder.LastPhaseMs = default;
        ImgCs.Codecs.Webp.Vp8lDecoder.ProfileEntropySplit = true;
        ImgCs.Codecs.Webp.Vp8lDecoder.LastEntropySplit = default;
        ImgCs.Codecs.Webp.Vp8lDecoder.EntropyInsertCacheMs = 0;
        if (!ImgCs.ImageCodec.TryDecodeInto(stream, destination, stride, out _, out _))
        {
            Console.WriteLine("插桩解码失败");
            return 1;
        }
        ImgCs.Codecs.Webp.Vp8lDecoder.ProfileMetaSplit = false;
        var outer = ImgCs.Codecs.Webp.Vp8lDecoder.MetaCacheMs + ImgCs.Codecs.Webp.Vp8lDecoder.MetaSubMs + ImgCs.Codecs.Webp.Vp8lDecoder.MetaGroupMs;
        var entropy = ImgCs.Codecs.Webp.Vp8lDecoder.LastPhaseMs.EntropyMs;
        var s = ImgCs.Codecs.Webp.Vp8lDecoder.LastEntropySplit;
        var sum = s.SymbolMs + s.CopyMs + s.RestMs;

        ImgCs.Codecs.Webp.Vp8lDecoder.LastPredictorMs = 0;
        ImgCs.Codecs.Webp.Vp8lDecoder.LastColorTransformMs = 0;
        ImgCs.Codecs.Webp.Vp8lDecoder.LastSubtractGreenMs = 0;
        ImgCs.Codecs.Webp.Vp8lDecoder.LastOtherTransformMs = 0;
        ImgCs.Codecs.Webp.Vp8lDecoder.M12Total = 0;
        ImgCs.Codecs.Webp.Vp8lDecoder.M12ClampHits = 0;
        ImgCs.Codecs.Webp.Vp8lDecoder.SymbolCounts = default;
        ImgCs.Codecs.Webp.Vp8lDecoder.PhaseTrace = true;
        ImgCs.Codecs.Webp.Vp8lDecoder.ProfileEntropySplit = false;
        ImgCs.Codecs.Webp.Vp8lDecoder.PredictModeHistogram.AsSpan().Clear();
        if (!ImgCs.ImageCodec.TryDecodeInto(stream, destination, stride, out _, out _))
        {
            Console.WriteLine("逆变换插桩解码失败");
            return 1;
        }
        ImgCs.Codecs.Webp.Vp8lDecoder.PhaseTrace = false;
        ImgCs.Codecs.Webp.Vp8lDecoder.ProfileEntropySplit = false;

        var inverse = ImgCs.Codecs.Webp.Vp8lDecoder.LastPhaseMs.InverseMs;
        var pred = ImgCs.Codecs.Webp.Vp8lDecoder.LastPredictorMs;
        var sc = ImgCs.Codecs.Webp.Vp8lDecoder.SymbolCounts;
        var literal = sc.Green - sc.CopyPixels - sc.CacheHits;
        var hist = ImgCs.Codecs.Webp.Vp8lDecoder.PredictModeHistogram;
        var modeTotal = 0L;
        for (var i = 1; i < hist.Length; i++) modeTotal += hist[i];

        Console.WriteLine(
            $"  热态 {best,7:F2} ms | 熵段 {entropy,7:F2}（循环外 {outer,6:F2}）| 逆变换 {inverse,7:F2}（预测 {pred,6:F2}）");
        Console.WriteLine(
            $"  主循环三段：符号 {s.SymbolMs,6:F2}（{s.SymbolMs * 100 / Math.Max(sum, 0.001),4:F1}%）| 拷贝 {s.CopyMs,6:F2}（{s.CopyMs * 100 / Math.Max(sum, 0.001),4:F1}%）| 其余 {s.RestMs,6:F2}（{s.RestMs * 100 / Math.Max(sum, 0.001),4:F1}%）| InsertCache {ImgCs.Codecs.Webp.Vp8lDecoder.EntropyInsertCacheMs,6:F2}");
        Console.WriteLine(
            $"  green 符号 {sc.Green}：字面量轮 {literal}（{literal * 100.0 / Math.Max(sc.Green, 1):F1}%）/ 缓存命中 {sc.CacheHits}（{sc.CacheHits * 100.0 / Math.Max(sc.Green, 1):F1}%）/ LZ77 拷贝像素 {sc.CopyPixels}（{sc.CopyPixels * 100.0 / Math.Max(sc.Green, 1):F1}%）");
        Console.WriteLine(
            $"  预测 mode 分布（{modeTotal} tile）：m1 {hist[2]} / m2 {hist[3]} / m12 {hist[13]} / 其余 {modeTotal - hist[2] - hist[3] - hist[13]} | m12 clamp 触发 {ImgCs.Codecs.Webp.Vp8lDecoder.M12ClampHits}（{ImgCs.Codecs.Webp.Vp8lDecoder.M12ClampHits * 100.0 / Math.Max(ImgCs.Codecs.Webp.Vp8lDecoder.M12Total, 1):F3}% of {ImgCs.Codecs.Webp.Vp8lDecoder.M12Total}）");

        return 0;
    }

/// <summary>RGBA 经参照编码器（ImageSharp）编码，与 MatrixRunner.MeasureExternalDecode 的产流同源。</summary>
    private static byte[] ImageSharp(byte[] rgba, int width, int height, SixLabors.ImageSharp.Formats.IImageEncoder encoder)
    {
        using var image = SixLabors.ImageSharp.Image.LoadPixelData<SixLabors.ImageSharp.PixelFormats.Rgba32>(rgba, width, height);
        using var ms = new MemoryStream();
        image.Save(ms, encoder);
        return ms.ToArray();
    }
}
