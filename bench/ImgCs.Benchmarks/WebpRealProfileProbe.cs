// 真实图 VP8L 段归因（2026-11-28 第七十九轮，用户裁决「引入新语料形态」）。
//
// 目的：external 观察批显示 WebP dec 真实图中位 1.42-1.45×（远超合成判定 1.19-1.25×），
// 其中 baby-lossless.png 576×576 达 3.205×（ours 22.86 对 ref 7.13）。本探针把指定 PNG
// （或目录批量）用参照编码器编码为 VP8L 后，跑同流两侧热态对比与四段归因，验证该比值
// 是否为 harness 口径假象，并取真实图特有形态数据。
//
// 用法：--kernel webp-real-profile <png 路径或目录>
using System.Diagnostics;

namespace ImgCs.Benchmarks;

internal static class WebpRealProfileProbe
{
    public static int Run(string? path)
    {
        var files = new List<string>();
        if (path is not null && Directory.Exists(path))
        {
            files.AddRange(Directory.GetFiles(path, "*.png").OrderBy(x => x, StringComparer.Ordinal));
        }
        else if (path is not null && File.Exists(path))
        {
            files.Add(path);
        }
        else
        {
            Console.WriteLine("用法：--kernel webp-real-profile <png 路径或目录>");
            return 1;
        }

        foreach (var file in files)
        {
            ProfileOne(file);
        }

        return 0;
    }

    private static void ProfileOne(string pngPath)
    {
        var png = File.ReadAllBytes(pngPath);
        if (!ImgCs.ImageCodec.TryReadInfo(png, out var info, out var infoError))
        {
            Console.WriteLine($"{Path.GetFileName(pngPath)} 读取信息失败：{infoError}");
            return;
        }

        var pixels = new byte[info.Width * info.Height * 4];
        if (!ImgCs.ImageCodec.TryDecodeInto(png, pixels, info.Width * 4, out _, out var decError))
        {
            Console.WriteLine($"{Path.GetFileName(pngPath)} PNG 解码失败：{decError}");
            return;
        }

        // 参照编码器产 VP8L 流（与 external 观察批的产流同源）
        var stream = ImageSharp(pixels, info.Width, info.Height, ReferenceEncoders.Webp(lossless: true));
        var written = stream.Length;

        var destination = new byte[info.Width * info.Height * 4];
        var stride = info.Width * 4;

        // 两侧热态 24 轮取末 6 轮中位（同封装：都写预分配目标；ref 侧经 Image.Load + CopyPixelDataTo）
        var ourTimes = new List<double>();
        var refTimes = new List<double>();
        for (var i = 0; i < 24; i++)
        {
            var watch = Stopwatch.StartNew();
            if (!ImgCs.ImageCodec.TryDecodeInto(stream, destination, stride, out _, out var decodeError))
            {
                Console.WriteLine($"{Path.GetFileName(pngPath)} 解码失败：{decodeError}");
                return;
            }
            watch.Stop();
            if (i >= 18) ourTimes.Add(watch.Elapsed.TotalMilliseconds);

            var refWatch = Stopwatch.StartNew();
            using (var refImage = SixLabors.ImageSharp.Image.Load<SixLabors.ImageSharp.PixelFormats.Rgba32>(new MemoryStream(stream)))
            {
                var refPixels = new byte[refImage.Width * refImage.Height * 4];
                refImage.CopyPixelDataTo(refPixels);
            }
            refWatch.Stop();
            if (i >= 18) refTimes.Add(refWatch.Elapsed.TotalMilliseconds);
        }

        ourTimes.Sort();
        refTimes.Sort();
        var ourMed = ourTimes[ourTimes.Count / 2];
        var refMed = refTimes[refTimes.Count / 2];

        // 四段归因（插桩单跑）
        ImgCs.Codecs.Webp.Vp8lDecoder.ResetMetaProfile();
        ImgCs.Codecs.Webp.Vp8lDecoder.ProfileMetaSplit = true;
        ImgCs.Codecs.Webp.Vp8lDecoder.LastPhaseMs = default;
        ImgCs.Codecs.Webp.Vp8lDecoder.ProfileEntropySplit = true;
        ImgCs.Codecs.Webp.Vp8lDecoder.LastEntropySplit = default;
        ImgCs.Codecs.Webp.Vp8lDecoder.EntropyInsertCacheMs = 0;
        ImgCs.ImageCodec.TryDecodeInto(stream, destination, stride, out _, out _);
        ImgCs.Codecs.Webp.Vp8lDecoder.ProfileMetaSplit = false;
        var outer = ImgCs.Codecs.Webp.Vp8lDecoder.MetaCacheMs + ImgCs.Codecs.Webp.Vp8lDecoder.MetaSubMs + ImgCs.Codecs.Webp.Vp8lDecoder.MetaGroupMs;
        var entropy = ImgCs.Codecs.Webp.Vp8lDecoder.LastPhaseMs.EntropyMs;

        ImgCs.Codecs.Webp.Vp8lDecoder.LastPredictorMs = 0;
        ImgCs.Codecs.Webp.Vp8lDecoder.SymbolCounts = default;
        ImgCs.Codecs.Webp.Vp8lDecoder.PredictModeHistogram.AsSpan().Clear();
        ImgCs.Codecs.Webp.Vp8lDecoder.PhaseTrace = true;
        ImgCs.ImageCodec.TryDecodeInto(stream, destination, stride, out _, out _);
        ImgCs.Codecs.Webp.Vp8lDecoder.PhaseTrace = false;
        ImgCs.Codecs.Webp.Vp8lDecoder.ProfileEntropySplit = false;

        var inverse = ImgCs.Codecs.Webp.Vp8lDecoder.LastPhaseMs.InverseMs;
        var sc = ImgCs.Codecs.Webp.Vp8lDecoder.SymbolCounts;
        var literal = sc.Green - sc.CopyPixels - sc.CacheHits;

        Console.WriteLine(
            $"{Path.GetFileName(pngPath),-28} {info.Width}x{info.Height} 流 {written,8} B | ours {ourMed,7:F2} ref {refMed,7:F2} 比值 {ourMed / refMed:F3}x"
            + $" | 熵段 {entropy / Math.Max(ourMed, 0.001) * 100,4:F0}% 逆变换 {inverse / Math.Max(ourMed, 0.001) * 100,4:F0}%"
            + $" | 字面量轮 {literal * 100.0 / Math.Max(sc.Green, 1),4:F1}% LZ77 像素 {sc.CopyPixels * 100.0 / Math.Max(sc.Green, 1),4:F1}% 缓存 {sc.CacheHits * 100.0 / Math.Max(sc.Green, 1),3:F1}%");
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
