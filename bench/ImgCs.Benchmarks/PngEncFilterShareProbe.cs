// PNG 编码滤波段占比探针（P1-5 决策依据，2026-12-14）。
//
// PngEncoder.LastPhaseMs 给出 Scan / Filter / Compress 三段耗时；本探针取中位占比，
// 滤波段低于 10% 即按方案停止条件搁置预筛改造。
// 用法：--kernel png-enc-filter-share
using System.Diagnostics;
using ImgCs.TestKit;

namespace ImgCs.Benchmarks;

internal static class PngEncFilterShareProbe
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

        const int Rounds = 9;
        var shares = new double[Rounds];
        var filters = new double[Rounds];
        ImgCs.Core.Diagnostics.Timing = true;
        try
        {
            for (var r = 0; r < Rounds; r++)
            {
                RunOnce();
                var phases = ImgCs.Codecs.Png.PngCodec.LastPhaseMs;
                var sum = phases.ScanMs + phases.FilterMs + phases.CompressMs;
                filters[r] = phases.FilterMs;
                shares[r] = sum > 0 ? 100.0 * phases.FilterMs / sum : 0;
            }
        }
        finally
        {
            ImgCs.Core.Diagnostics.Timing = false;
        }

        Array.Sort(shares);
        Array.Sort(filters);
        Console.WriteLine($"png-enc-filter-share.PhotoLike filterMs={filters[Rounds / 2]:F2} share={shares[Rounds / 2]:F2}%");
        return 0;
    }
}
