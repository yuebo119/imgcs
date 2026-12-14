// PNG 行滤波逐滤波器耗时探针（P1-5 决策依据，2026-12-14）。
//
// 对同一行集合分别计时五种 RowFilter.Apply，给出各滤波器成本与总成本，
// 用于判断"跳过某几种精确计算"的理论上界是否值得产物变化。
// 用法：--kernel png-filter-cost
using System.Diagnostics;
using ImgCs.TestKit;

namespace ImgCs.Benchmarks;

internal static class PngFilterCostProbe
{
    public static int Run()
    {
        const int width = 1920;
        const int height = 256;
        const int bpp = 4;
        var rowBytes = width * bpp;
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 0xBEEF);
        var current = new byte[rowBytes];
        var previous = new byte[rowBytes];
        var output = new byte[rowBytes];

        // 取 64 行做代表，避免整图缓存抖动影响。
        var rows = Math.Min(64, height);
        double TimeFilter(int filter)
        {
            for (var i = 0; i < 3; i++)
            {
                for (var y = 0; y < rows; y++) ImgCs.Codecs.Png.Kernels.RowFilter.Apply(filter, bpp, current, previous, output);
            }

            const int Rounds = 15;
            var samples = new double[Rounds];
            for (var r = 0; r < Rounds; r++)
            {
                var watch = Stopwatch.StartNew();
                for (var y = 0; y < rows; y++)
                {
                    Buffer.BlockCopy(rgba, y * width * 4, current, 0, rowBytes);
                    ImgCs.Codecs.Png.Kernels.RowFilter.Apply(filter, bpp, current, previous, output);
                }

                watch.Stop();
                samples[r] = watch.Elapsed.TotalMilliseconds;
            }

            Array.Sort(samples);
            return samples[Rounds / 2];
        }

        var costs = new double[5];
        for (var filter = 0; filter <= 4; filter++) costs[filter] = TimeFilter(filter);
        var total = costs.Sum();
        Console.WriteLine($"png-filter-cost ms=0:{costs[0]:F3} 1:{costs[1]:F3} 2:{costs[2]:F3} 3:{costs[3]:F3} 4:{costs[4]:F3} total={total:F3} share3={100 * costs[3] / total:F1}% share34={100 * (costs[3] + costs[4]) / total:F1}%");
        return 0;
    }
}
