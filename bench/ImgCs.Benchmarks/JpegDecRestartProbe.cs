// JPEG 重启密集解码探针（P2-1 决策依据，2026-12-14）。
//
// 用对照实现编码带密集重启标记的 1920×1080 JPEG（RestartInterval=8），测量本库解码耗时。
// 重启定位走 EntropyBitReader.Position，用于验证增量游标相对逐次重扫的收益。
// 用法：--kernel jpeg-dec-restart
using System.Diagnostics;
using ImgCs.TestKit;
using Sdcb.SimdCodecs;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.PixelFormats;
using SdcbImageFormat = Sdcb.SimdCodecs.Abstractions.ImageFormat;

namespace ImgCs.Benchmarks;

internal static class JpegDecRestartProbe
{
    public static int Run()
    {
        const int width = 1920;
        const int height = 1080;
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 0xBEEF);

        using var image = Image.LoadPixelData<Rgba32>(rgba, width, height);
        using var pngStream = new MemoryStream();
        image.Save(pngStream, new PngEncoder());
        using var decoded = ImageCodecs.Decode(pngStream.ToArray(), Sdcb.SimdCodecs.Abstractions.PixelFormat.Rgba32);
        using var output = new MemoryStream();
        ImageCodecs.Encode(
            decoded.Pixels, decoded.Width, decoded.Height, decoded.Format, SdcbImageFormat.Jpeg, output, decoded.Stride,
            new Sdcb.SimdCodecs.Jpeg.JpegEncodeOptions { Quality = 85, RestartInterval = 8 },
            metadata: null);
        var jpeg = output.ToArray();

        var destination = new byte[width * height * 4];
        void RunOnce()
        {
            if (!ImgCs.ImageCodec.TryDecodeInto(jpeg, destination, width * 4, out _, out var error, ImgCs.DecodeOptions.Default))
            {
                throw new InvalidOperationException($"decode failed: {error}");
            }
        }

        for (var i = 0; i < 2; i++) RunOnce();

        const int Rounds = 11;
        var samples = new double[Rounds];
        for (var r = 0; r < Rounds; r++)
        {
            var watch = Stopwatch.StartNew();
            RunOnce();
            watch.Stop();
            samples[r] = watch.Elapsed.TotalMilliseconds;
        }

        Array.Sort(samples);
        Console.WriteLine($"jpeg-dec-restart.PhotoLike {samples[Rounds / 2]:F4}（输入 {jpeg.Length} B）");
        return 0;
    }
}
