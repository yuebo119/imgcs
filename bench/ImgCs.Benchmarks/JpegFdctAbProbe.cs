// JPEG FDCT 段量化占比（2026-11-27）。
//
// 背景：本轮验证 8 列并行 AAN 时发现，FDCT 段的成本大头不在变换本身而在量化。
// 台账旧记「量化几乎零成本（−1.4%，--kernel jpeg-fdct-quant，2026-11-21）」与实测矛盾，
// 本探针用 SkipQuantize 开关在同一进程内给出量化段的边际成本。
//
// 结论（2026-11-27，4096 块、真实 q85 量化表）：变换 0.37 ms、量化 0.90 ms，量化占段 71%。
// 由此排除两条候选：①乘法倒数替代整数除法（实测反慢 8–14%，除法可流水线重叠，不占内存带宽）；
// ②AAN 蝶形（变换本身只快 1.08×，且其量化路径比矩阵法慢 76%）。
//
// 用法：--kernel jpeg-fdct-ab [<块数>]，缺省 4096
using System.Diagnostics;
using ImgCs.Codecs.Jpeg.Kernels;

namespace ImgCs.Benchmarks;

internal static class JpegFdctAbProbe
{
    public static int Run(string? arg)
    {
        var blocks = arg is not null && int.TryParse(arg, out var n) ? n : 4096;
        var pixels = new int[blocks * 64];
        var random = new Random(0xBEEF);
        for (var i = 0; i < pixels.Length; i++) pixels[i] = random.Next(-128, 128);

        // 真实量化表（q85 亮度表，zigzag 序）
        var quant = new byte[64];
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
        for (var i = 0; i < 64; i++) quant[i] = (byte)Math.Max(1, (baseTable[i] * 30 + 50) / 100);

        var scratch = new int[128];
        var block = new int[64];
        var output = new int[blocks * 64];

        void RunAll(int[] dst)
        {
            for (var b = 0; b < blocks; b++)
            {
                pixels.AsSpan(b * 64, 64).CopyTo(block);
                ForwardDct.Transform(block, scratch, quant);
                block.CopyTo(dst, b * 64);
            }
        }

        try
        {
            for (var i = 0; i < 3; i++)
            {
                RunAll(output);
            }

            const int Rounds = 24;
            var withQ = new double[Rounds];
            var withoutQ = new double[Rounds];
            for (var r = 0; r < Rounds; r++)
            {
                var doQuantFirst = (r & 1) == 0;
                if (doQuantFirst)
                {
                    ForwardDct.SkipQuantize = false;
                    withQ[r] = Time(() => RunAll(output));
                    ForwardDct.SkipQuantize = true;
                    withoutQ[r] = Time(() => RunAll(output));
                }
                else
                {
                    ForwardDct.SkipQuantize = true;
                    withoutQ[r] = Time(() => RunAll(output));
                    ForwardDct.SkipQuantize = false;
                    withQ[r] = Time(() => RunAll(output));
                }
            }

            static double Median(double[] xs, int from)
            {
                var tail = xs[from..];
                Array.Sort(tail);
                return tail.Length % 2 == 1 ? tail[tail.Length / 2] : (tail[tail.Length / 2 - 1] + tail[tail.Length / 2]) / 2;
            }

            var mq = Median(withQ, Rounds - 6);
            var mn = Median(withoutQ, Rounds - 6);
            Console.WriteLine(
                $"jpeg.fdct.ab {blocks} 块 | 变换+量化 {mq:F3} ms | 仅变换 {mn:F3} ms | "
                + $"量化 {mq - mn:F3} ms（占段 {(mq - mn) * 100 / mq:F1}%）");

            // 蝶形 8 列并行 vs 矩阵法：数值差异 + 同进程交替耗时
            var matrixOut = new int[blocks * 64];
            var butterflyOut = new int[blocks * 64];
            void RunButterfly(int[] dst)
            {
                for (var b = 0; b < blocks; b++)
                {
                    pixels.AsSpan(b * 64, 64).CopyTo(block);
                    ForwardDct.TransformButterfly(block, scratch, quant);
                    block.CopyTo(dst, b * 64);
                }
            }

            for (var i = 0; i < 3; i++)
            {
                RunButterfly(butterflyOut);
            }

            RunAll(matrixOut);

            var diffCount = 0;
            long diffSum = 0;
            var diffMax = 0;
            for (var i = 0; i < matrixOut.Length; i++)
            {
                var d = Math.Abs(matrixOut[i] - butterflyOut[i]);
                if (d == 0) continue;
                diffCount++;
                diffSum += d;
                if (d > diffMax) diffMax = d;
            }

            Console.WriteLine(
                $"矩阵 vs 蝶形：差异系数 {diffCount}/{matrixOut.Length}（{100.0 * diffCount / matrixOut.Length:F2}%），"
                + $"平均 |d| {(diffCount > 0 ? (double)diffSum / diffCount : 0):F2}，最大 {diffMax}");

            var matrixMs = new double[24];
            var butterflyMs = new double[24];
            for (var r = 0; r < 24; r++)
            {
                if ((r & 1) == 0)
                {
                    matrixMs[r] = Time(() => RunAll(matrixOut));
                    butterflyMs[r] = Time(() => RunButterfly(butterflyOut));
                }
                else
                {
                    butterflyMs[r] = Time(() => RunButterfly(butterflyOut));
                    matrixMs[r] = Time(() => RunAll(matrixOut));
                }
            }

            var matrixMedian = Median(matrixMs, 18);
            var butterflyMedian = Median(butterflyMs, 18);
            Console.WriteLine(
                $"jpeg.fdct.butterfly {blocks} 块 | 矩阵 {matrixMedian:F3} ms | 蝶形 {butterflyMedian:F3} ms | "
                + $"矩阵/蝶形 {matrixMedian / butterflyMedian:F3}x");

            // 纯变换对照（不量化）：剥离量化段后的形态差
            try
            {
                ForwardDct.SkipQuantize = true;
                for (var i = 0; i < 3; i++)
                {
                    RunAll(matrixOut);
                    RunButterfly(butterflyOut);
                }

                var pureMatrix = new double[24];
                var pureButterfly = new double[24];
                for (var r = 0; r < 24; r++)
                {
                    pureMatrix[r] = Time(() => RunAll(matrixOut));
                    pureButterfly[r] = Time(() => RunButterfly(butterflyOut));
                }

                Console.WriteLine(
                    $"纯变换：矩阵 {Median(pureMatrix, 18):F3} ms | 蝶形 {Median(pureButterfly, 18):F3} ms | "
                    + $"矩阵/蝶形 {Median(pureMatrix, 18) / Median(pureButterfly, 18):F3}x");
            }
            finally
            {
                ForwardDct.SkipQuantize = false;
            }

            // 已知块数值对比（全 128 的 DCT 只有 DC = 8×128 = 1024，其余为 0）
            var known = new int[64];
            Array.Fill(known, 128);
            var matrixBlock = new int[64];
            known.CopyTo(matrixBlock, 0);
            ForwardDct.Transform(matrixBlock, scratch, quant);
            var butterflyBlock = new int[64];
            known.CopyTo(butterflyBlock, 0);
            ForwardDct.TransformButterfly(butterflyBlock, scratch, quant);
            Console.WriteLine("全128块 矩阵: " + string.Join(",", matrixBlock.AsSpan(0, 8).ToArray()));
            Console.WriteLine("全128块 蝶形: " + string.Join(",", butterflyBlock.AsSpan(0, 8).ToArray()));
        }
        finally
        {
            ForwardDct.SkipQuantize = false;
        }

        return 0;
    }

    private static double Time(Action action)
    {
        var sw = Stopwatch.StartNew();
        action();
        sw.Stop();
        return sw.Elapsed.TotalMilliseconds;
    }
}
