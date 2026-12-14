// WebP 无损档位耗时与体积探针（P1-3 决策依据，2026-12-14）。
//
// Fast 单遍（稀疏形态）与 Default（稀疏 + 稠密）对比：给出稀疏遍的耗时占比，
// 以及稠密遍是否在所有语料上都胜出（Default 体积 < Fast 体积即稠密胜）。
// 用法：--kernel webp-ll-effort
using System.Diagnostics;
using ImgCs;
using ImgCs.TestKit;

namespace ImgCs.Benchmarks;

internal static class WebpLlEffortProbe
{
    public static int Run()
    {
        const int width = 512;
        const int height = 512;
        var profiles = new[]
        {
            TestCorpusProfile.PhotoLike, TestCorpusProfile.Gradient,
            TestCorpusProfile.UiLowEntropy, TestCorpusProfile.WhiteNoise,
        };

        foreach (var profile in profiles)
        {
            var rgba = TestCorpus.Build(profile, width, height, 0xBEEF);
            var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Webp);
            var destination = new byte[bound];

            (double Ms, int Bytes) Measure(WebpLosslessEffort effort)
            {
                void RunOnce()
                {
                    if (!ImageCodec.TryEncodeWebpLossless(rgba, width, height, width * 4, new WebpLosslessEncodeOptions { Effort = effort }, destination, out _, out var error))
                    {
                        throw new InvalidOperationException($"encode failed: {error}");
                    }
                }

                for (var i = 0; i < 2; i++) RunOnce();
                const int Rounds = 9;
                var samples = new double[Rounds];
                var bytes = 0;
                for (var r = 0; r < Rounds; r++)
                {
                    var watch = Stopwatch.StartNew();
                    ImageCodec.TryEncodeWebpLossless(rgba, width, height, width * 4, new WebpLosslessEncodeOptions { Effort = effort }, destination, out bytes, out _);
                    watch.Stop();
                    samples[r] = watch.Elapsed.TotalMilliseconds;
                }

                Array.Sort(samples);
                return (samples[Rounds / 2], bytes);
            }

            var fast = Measure(WebpLosslessEffort.Fast);
            var def = Measure(WebpLosslessEffort.Default);
            var high = Measure(WebpLosslessEffort.High);
            Console.WriteLine($"{profile}: fast={fast.Ms:F2}ms/{fast.Bytes}B default={def.Ms:F2}ms/{def.Bytes}B high={high.Ms:F2}ms/{high.Bytes}B sparseShare={100 * fast.Ms / def.Ms:F1}%");
        }

        return 0;
    }
}
