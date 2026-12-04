// JPEG 缩放解码段级探针（T-O07，2026-12-04）。
//
// 背景：JpegScaledDecoder.FillRow 每输出像素一次 x / horizontalRatio 整数除法（12 MP 1/2 档
// 约 900 万次），已特化为恒等/右移。本探针用 1920×1080 PhotoLike JPEG 以 ScaleDenom=2 解码，
// 24 轮取中位，供 ab-verify 对比改前/改后段级耗时。
//
// 用法：--kernel jpeg-scaled
using System.Diagnostics;
using ImgCs.TestKit;
using SixLabors.ImageSharp.Formats.Jpeg;

namespace ImgCs.Benchmarks;

internal static class JpegScaledProbe
{
    public static int Run(string? arg)
    {
        const int width = 1920;
        const int height = 1080;
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 0xBEEF);
        using var image = SixLabors.ImageSharp.Image.LoadPixelData<SixLabors.ImageSharp.PixelFormats.Rgba32>(rgba, width, height);
        using var stream = new MemoryStream();
        image.Save(stream, new JpegEncoder { Quality = 85 });
        var data = stream.ToArray();

        var outWidth = (width + 1) / 2;
        var outHeight = (height + 1) / 2;
        var destination = new byte[outWidth * outHeight * 4];
        var options = new ImgCs.DecodeOptions { ScaleDenom = 2 };

        void RunOnce()
        {
            if (!ImgCs.ImageCodec.TryDecodeInto(data, destination, outWidth * 4, out _, out _, options))
            {
                throw new InvalidOperationException("scaled decode failed");
            }
        }

        for (var i = 0; i < 5; i++) RunOnce();

        const int Rounds = 24;
        var samples = new double[Rounds];
        for (var r = 0; r < Rounds; r++)
        {
            var watch = Stopwatch.StartNew();
            RunOnce();
            watch.Stop();
            samples[r] = watch.Elapsed.TotalMilliseconds;
        }

        Array.Sort(samples);
        var median = samples[Rounds / 2];
        Console.WriteLine($"jpeg.scaled 1920x1080->{outWidth}x{outHeight} scale=2 {median:F3} ms");
        return 0;
    }
}
