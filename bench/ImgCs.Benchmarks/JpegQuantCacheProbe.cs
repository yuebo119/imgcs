// JPEG 量化表缓存段级 A/B（T-O06，2026-12-04）。
//
// 背景：ForwardDct 的量化向量缓存原为单槽（按引用比较），4:2:0 下亮/色表交替必重建
// （每 MCU 两次 64 项填充）。改为 4 槽缓存后交替命中。本探针借 ForwardDct.QuantCacheSlots
// 在同一进程内跑「1 槽（交替必重建）」与「4 槽（交替命中）」两种配置，各喂同一对亮/色表对象，
// 24 轮交替取末 6 轮中位。比值 = 1 槽耗时 / 4 槽耗时（>1 表示 4 槽更快）。
//
// 用法：--kernel jpeg-quant-cache [<块数>]，缺省 4096
using System.Diagnostics;
using ImgCs.Codecs.Jpeg.Kernels;

namespace ImgCs.Benchmarks;

internal static class JpegQuantCacheProbe
{
    public static int Run(string? arg)
    {
        var blocks = arg is not null && int.TryParse(arg, out var n) ? n : 4096;
        var pixels = new int[blocks * 64];
        var random = new Random(0xBEEF);
        for (var i = 0; i < pixels.Length; i++) pixels[i] = random.Next(-128, 128);

        var luma = BuildQuant(30);
        var chroma = BuildQuant(45);

        var scratch = new int[128];
        var block = new int[64];
        var output = new int[blocks * 64];

        // 4:2:0 形态：连续 4 个亮块、再 Cb、再 Cr，此处简化为亮/色交替，等效触发亮↔色切换。
        void Run(int slots)
        {
            ForwardDct.QuantCacheSlots = slots;
            for (var b = 0; b < blocks; b++)
            {
                pixels.AsSpan(b * 64, 64).CopyTo(block);
                ForwardDct.Transform(block, scratch, (b & 1) == 0 ? luma : chroma);
                block.CopyTo(output, b * 64);
            }
        }

        try
        {
            for (var i = 0; i < 3; i++) { Run(4); Run(1); }

            const int Rounds = 24;
            var four = new double[Rounds];
            var one = new double[Rounds];
            for (var r = 0; r < Rounds; r++)
            {
                var fourFirst = (r & 1) == 0;
                if (fourFirst) { four[r] = Time(() => Run(4)); one[r] = Time(() => Run(1)); }
                else { one[r] = Time(() => Run(1)); four[r] = Time(() => Run(4)); }
            }

            var m4 = Median(four, Rounds - 6);
            var m1 = Median(one, Rounds - 6);
            var ratio = m1 / m4;
            Console.WriteLine(
                $"jpeg.quant-cache {blocks} 块 | 4槽 {m4:F3} ms | 1槽 {m1:F3} ms | "
                + $"4槽/1槽 加速 {ratio:F3}x（{(m1 - m4) * 100 / m1:F2}% 段内节省）");
            Console.WriteLine(ratio >= 1.02
                ? "T-O06 判断：≥2% 出带，4 槽缓存值得接入"
                : "T-O06 判断：<2% 噪声带内，不接入（登记证伪）");
            return ratio >= 1.02 ? 0 : 1;
        }
        finally
        {
            ForwardDct.QuantCacheSlots = 4;
        }
    }

    private static byte[] BuildQuant(int scale)
    {
        byte[] baseTable =
        [
            16, 11, 10, 16, 24, 40, 51, 61,
            12, 12, 14, 19, 26, 58, 60, 55,
            14, 13, 16, 24, 40, 57, 69, 56,
            14, 17, 22, 29, 51, 87, 80, 62,
            18, 22, 37, 56, 68, 109, 103, 77,
            24, 35, 55, 64, 81, 104, 113, 92,
            49, 64, 78, 87, 103, 121, 120, 101,
            72, 92, 95, 98, 112, 100, 103, 99,
        ];
        var quant = new byte[64];
        for (var i = 0; i < 64; i++) quant[i] = (byte)Math.Clamp((baseTable[i] * scale + 50) / 100, 1, 255);
        return quant;
    }

    private static double Median(double[] xs, int from)
    {
        var tail = xs[from..];
        Array.Sort(tail);
        return tail.Length % 2 == 1 ? tail[tail.Length / 2] : (tail[tail.Length / 2 - 1] + tail[tail.Length / 2]) / 2;
    }

    private static double Time(Action action)
    {
        var sw = Stopwatch.StartNew();
        action();
        sw.Stop();
        return sw.Elapsed.TotalMilliseconds;
    }
}
