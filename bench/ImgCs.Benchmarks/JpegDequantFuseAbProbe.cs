// JPEG progressive 重建段「反量化融合进 IDCT 入口」A/B（2026-11-30 /goal 第四轮，JP-N1）。
//
// 背景（数据流分析）：progressive 末遍重建每块走 Dequantize（8 次 vpmulld + 8 次 32 B store
// 到 scratch）→ IdctVector.Transform（8 次 32 B load 自 scratch）。每块 256 B 的 L1 写 + 读。
// B 版 TransformDequant：入口 8 行装载后各乘一行量化向量，乘法次数相同、寄存器压力不变。
//
// A：Dequantize（JpegProgressiveDecoder 同形态）+ Transform。B：TransformDequant。
// 同进程交替 24 轮取末 6 轮中位；产物逐字节一致是前置条件。
//
// 用法：--kernel jpeg-dequant-fuse-ab <块数>，缺省 16384
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using ImgCs.Codecs.Jpeg.Kernels;

namespace ImgCs.Benchmarks;

internal static class JpegDequantFuseAbProbe
{
    public static int Run(string? arg)
    {
        if (!IdctVector.IsSupported)
        {
            Console.WriteLine("本机不支持 AVX2");
            return 0;
        }

        var blocks = arg is not null && int.TryParse(arg, out var n) ? n : 16384;
        var coefficients = new int[blocks * 64];
        var random = new Random(0xBEEF);
        for (var b = 0; b < blocks; b++)
        {
            var block = coefficients.AsSpan(b * 64, 64);
            block.Clear();
            // 渐进式末遍：系数已含各次逼近的位，分布偏小
            for (var i = 0; i < 64; i++)
            {
                if (random.Next(100) < 40) block[i] = random.Next(-32, 33) * (1 << random.Next(0, 4));
            }
        }

        var quant = new int[64];
        for (var i = 0; i < 64; i++) quant[i] = 1 + (i * 7) % 60;

        var outA = new byte[blocks * 64];
        var outB = new byte[blocks * 64];
        var scratch = new int[128];

        void RunA(byte[] dst)
        {
            for (var b = 0; b < blocks; b++)
            {
                var c = coefficients.AsSpan(b * 64, 64);
                var d = scratch.AsSpan(64, 64);
                Dequantize(c, quant, d);
                IdctVector.Transform(d, dst.AsSpan(b * 64, 64), 0, 8);
            }
        }

        void RunB(byte[] dst)
        {
            for (var b = 0; b < blocks; b++)
            {
                IdctVector.TransformDequant(coefficients.AsSpan(b * 64, 64), quant, dst.AsSpan(b * 64, 64), 0, 8);
            }
        }

        RunA(outA);
        RunB(outB);
        var mismatch = 0;
        for (var i = 0; i < outA.Length; i++)
        {
            if (outA[i] != outB[i]) mismatch++;
        }

        Console.WriteLine($"产物对拍：{mismatch} / {outA.Length} 处不一致（须为 0）");
        if (mismatch != 0) return 1;

        const int Rounds = 24;
        var aTimes = new double[Rounds];
        var bTimes = new double[Rounds];
        for (var r = 0; r < Rounds; r++)
        {
            if ((r & 1) == 0)
            {
                aTimes[r] = Time(() => RunA(outA));
                bTimes[r] = Time(() => RunB(outB));
            }
            else
            {
                bTimes[r] = Time(() => RunB(outB));
                aTimes[r] = Time(() => RunA(outA));
            }
        }

        var aMed = Median(Tail(aTimes));
        var bMed = Median(Tail(bTimes));
        Console.WriteLine($"A（Dequantize + Transform）：{aMed:F3} ms（{blocks} 块）");
        Console.WriteLine($"B（TransformDequant 融合）：{bMed:F3} ms");
        Console.WriteLine($"B/A = {bMed / aMed:F4}");
        return 0;
    }

    /// <summary>与 JpegProgressiveDecoder.Dequantize 同形态。</summary>
    private static void Dequantize(ReadOnlySpan<int> coefficients, ReadOnlySpan<int> quantNatural, Span<int> destination)
    {
        ref var c0 = ref MemoryMarshal.GetReference(coefficients);
        ref var q0 = ref MemoryMarshal.GetReference(quantNatural);
        ref var d0 = ref MemoryMarshal.GetReference(destination);
        for (var i = 0; i < 64; i += 8)
        {
            var c = Vector256.LoadUnsafe(ref c0, (nuint)i);
            var q = Vector256.LoadUnsafe(ref q0, (nuint)i);
            (c * q).StoreUnsafe(ref d0, (nuint)i);
        }
    }

    private static double Time(Action action)
    {
        var sw = Stopwatch.StartNew();
        action();
        sw.Stop();
        return sw.Elapsed.TotalMilliseconds;
    }

    private static double[] Tail(double[] all)
    {
        var sorted = new double[6];
        Array.Copy(all, all.Length - 6, sorted, 0, 6);
        Array.Sort(sorted);
        return sorted;
    }

    private static double Median(double[] sorted) => (sorted[2] + sorted[3]) / 2;
}
