// JPEG 444 enc 采样段「三路联合」A/B（2026-11-30 /goal 第二轮，JE-N1）。
//
// 背景（链路数据流分析）：444 MCU 内 Y 块走 LumaSample.SampleBlockAuto（独立 RGBA 装载
// + 三通道 shuffle + 宽化），Cb/Cr 走 SampleBlock444DualVector128（第二次 RGBA 装载
// + 三通道 shuffle + 宽化）。同一 8×8 RGBA 区域被装载两次、R/G/B 宽化两遍。
// B 版一次 32 B 装载 + 一次宽化同时产 Y/Cb/Cr 三块。
//
// A：现路径（Y 独立 + 色度 dual）。B：SampleBlock444TripleVector256。
// 同进程交替 24 轮取末 6 轮中位；三块逐值一致是前置条件。
//
// 用法：--kernel jpeg-444-triple-ab <块数>，缺省 16384
using System;
using System.Diagnostics;
using ImgCs.Codecs.Jpeg.Kernels;

namespace ImgCs.Benchmarks;

internal static class Jpeg444TripleAbProbe
{
    public static int Run(string? arg)
    {
        var blocks = arg is not null && int.TryParse(arg, out var n) ? n : 16384;
        const int width = 1920;
        const int stride = width * 4;
        var rows = (blocks + 239) / 240;
        var rgba = new byte[rows * 8 * stride];
        var random = new Random(0xBEEF);
        random.NextBytes(rgba);

        var yA = new int[64]; var cbA = new int[64]; var crA = new int[64];
        var yB = new int[64]; var cbB = new int[64]; var crB = new int[64];

        void RunA(int[] y, int[] cb, int[] cr)
        {
            for (var b = 0; b < blocks; b++)
            {
                var row = (b / 240) * 8;
                var col = (b % 240) * 8;
                var slice = rgba.AsSpan(row * stride + col * 4);
                LumaSample.SampleBlockAuto(slice, stride, y);
                ChromaSample.SampleBlock444DualVector128(slice, stride, cb, cr);
            }
        }

        void RunB(int[] y, int[] cb, int[] cr)
        {
            for (var b = 0; b < blocks; b++)
            {
                var row = (b / 240) * 8;
                var col = (b % 240) * 8;
                var slice = rgba.AsSpan(row * stride + col * 4);
                ChromaSample.SampleBlock444TripleVector256(slice, stride, y, cb, cr);
            }
        }

        RunA(yA, cbA, crA);
        RunB(yB, cbB, crB);
        int my = 0, mcb = 0, mcr = 0;
        for (var i = 0; i < 64; i++)
        {
            if (yA[i] != yB[i]) my++;
            if (cbA[i] != cbB[i]) mcb++;
            if (crA[i] != crB[i]) mcr++;
        }

        Console.WriteLine($"产物对拍（末块三通道）：Y {my}/64 Cb {mcb}/64 Cr {mcr}/64；Y A[0..3]={yA[0]},{yA[1]},{yA[2]},{yA[3]} B[0..3]={yB[0]},{yB[1]},{yB[2]},{yB[3]}");
        var mismatch = my + mcb + mcr;
        if (mismatch != 0) return 1;

        const int Rounds = 24;
        var aTimes = new double[Rounds];
        var bTimes = new double[Rounds];
        for (var r = 0; r < Rounds; r++)
        {
            if ((r & 1) == 0)
            {
                aTimes[r] = Time(() => RunA(yA, cbA, crA));
                bTimes[r] = Time(() => RunB(yB, cbB, crB));
            }
            else
            {
                bTimes[r] = Time(() => RunB(yB, cbB, crB));
                aTimes[r] = Time(() => RunA(yA, cbA, crA));
            }
        }

        var aMed = Median(Tail(aTimes));
        var bMed = Median(Tail(bTimes));
        Console.WriteLine($"A（Y 独立 + 色度 dual）：{aMed:F3} ms（{blocks} 块）");
        Console.WriteLine($"B（三路联合）：{bMed:F3} ms");
        Console.WriteLine($"B/A = {bMed / aMed:F4}");
        return 0;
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
