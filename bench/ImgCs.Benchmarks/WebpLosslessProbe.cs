// WebP 无损解码段级探针（T-R04，2026-12-04）。
//
// 背景：Vp8lDecoder 末尾对整帧做 RgbaToBgra 换序；T-R04 在「最后应用的变换是 SubtractGreen」时
// 与换序融合，省一整帧读 + 一整帧写。本探针用 1920×1080 PhotoLike 的参照编码无损流，
// 24 轮取中位，供 ab-verify 对比融合前后。
//
// 用法：--kernel webp-lossless-dec
using System.Diagnostics;
using ImgCs.TestKit;

namespace ImgCs.Benchmarks;

internal static class WebpLosslessProbe
{
    public static int Run(string? arg)
    {
        const int width = 1920;
        const int height = 1080;
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 0xBEEF);
        using var image = SixLabors.ImageSharp.Image.LoadPixelData<SixLabors.ImageSharp.PixelFormats.Rgba32>(rgba, width, height);
        using var stream = new MemoryStream();
        image.Save(stream, new SixLabors.ImageSharp.Formats.Webp.WebpEncoder
        {
            FileFormat = SixLabors.ImageSharp.Formats.Webp.WebpFileFormatType.Lossless,
        });
        var data = stream.ToArray();

        var destination = new byte[width * height * 4];
        void RunOnce()
        {
            if (!ImgCs.ImageCodec.TryDecodeInto(data, destination, width * 4, out _, out var error, ImgCs.DecodeOptions.Default))
            {
                throw new InvalidOperationException($"webp lossless decode failed: {error}");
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
        Console.WriteLine($"webp.lossless-dec 1920x1080 {samples[Rounds / 2]:F3} ms");
        return 0;
    }
}
