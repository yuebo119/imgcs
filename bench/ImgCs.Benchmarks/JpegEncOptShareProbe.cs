// JPEG 优化档编码耗时探针（P1-1 决策依据，2026-12-14）。
//
// 只测 OptimizeHuffmanTables=true 的单次编码耗时，供 ab-verify 对基线/当前实现做同批比值。
// 产物逐字节一致性由仓库外 jpeghash 探针单独核对。
// 用法：--kernel jpeg-enc-opt
using System.Diagnostics;
using ImgCs.TestKit;

namespace ImgCs.Benchmarks;

internal static class JpegEncOptShareProbe
{
    public static int Run()
    {
        const int width = 1920;
        const int height = 1080;
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 0xBEEF);
        var bound = ImgCs.ImageCodec.GetMaxEncodedSize(width, height, ImgCs.ImageFormat.Jpeg);
        var destination = new byte[bound];
        var options = new ImgCs.JpegEncodeOptions { Quality = 85, Sampling = ImgCs.JpegSampling.Ycbcr420, OptimizeHuffmanTables = true };

        for (var i = 0; i < 3; i++)
        {
            if (!ImgCs.ImageCodec.TryEncodeJpeg(rgba, width, height, width * 4, options, destination, out _, out _)) throw new InvalidOperationException("encode failed");
        }

        const int Rounds = 11;
        var samples = new double[Rounds];
        for (var r = 0; r < Rounds; r++)
        {
            var watch = Stopwatch.StartNew();
            if (!ImgCs.ImageCodec.TryEncodeJpeg(rgba, width, height, width * 4, options, destination, out _, out _)) throw new InvalidOperationException("encode failed");
            watch.Stop();
            samples[r] = watch.Elapsed.TotalMilliseconds;
        }

        Array.Sort(samples);
        Console.WriteLine($"jpeg-enc-opt.PhotoLike {samples[Rounds / 2]:F4}");
        return 0;
    }
}
