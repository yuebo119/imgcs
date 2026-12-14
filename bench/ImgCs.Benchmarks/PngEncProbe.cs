// PNG 编码耗时探针（P1-5 决策依据，2026-12-14）。
// 只测默认选项下 1920×1080 PhotoLike 的单次编码耗时，供 ab-verify 做同批比值。
// 用法：--kernel png-enc
using System.Diagnostics;
using ImgCs.TestKit;

namespace ImgCs.Benchmarks;

internal static class PngEncProbe
{
    public static int Run()
    {
        const int width = 1920;
        const int height = 1080;
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 0xBEEF);
        var bound = ImgCs.ImageCodec.GetMaxEncodedSize(width, height, ImgCs.ImageFormat.Png);
        var destination = new byte[bound];

        void RunOnce()
        {
            if (!ImgCs.ImageCodec.TryEncodePng(rgba, width, height, width * 4, ImgCs.PngEncodeOptions.Default, destination, out _, out var error))
            {
                throw new InvalidOperationException($"png encode failed: {error}");
            }
        }

        for (var i = 0; i < 3; i++) RunOnce();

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
        Console.WriteLine($"png-enc.PhotoLike {samples[Rounds / 2]:F4}");
        return 0;
    }
}
