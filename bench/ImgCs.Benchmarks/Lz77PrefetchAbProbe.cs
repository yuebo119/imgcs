// VP8L LZ77 大距离拷贝 prefetch A/B（2026-11-30 V-N18）。
//
// 背景：PhotoLike 判定流平均 copy distance 14613 像素（约 58 KB，落在 L2），
// 平均 chunk 16 像素（Vector256 2 条 load+store/块，约 39 万次调用）。
// load 延迟若未被 OoO 完全重叠，拷贝前预取下一块源行可见收益。
//
// A：现生产形态（chunk 循环 Vector256 直拷，无 prefetch）。
// B：同形态 + 每块拷贝前 Prefetch0 下一块源行（提前一个块的预取窗口）。
// 模拟语料：8.3 MB 像素缓冲 + 与判定流同分布的 distance/chunk 序列。
//
// 用法：--kernel lz77-prefetch-ab [<拷贝次数>]，缺省 390000
using System.Diagnostics;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace ImgCs.Benchmarks;

internal static class Lz77PrefetchAbProbe
{
    public static int Run(string? arg)
    {
        if (!Vector256.IsHardwareAccelerated)
        {
            Console.WriteLine("本机不支持 AVX2");
            return 0;
        }

        var copies = arg is not null && int.TryParse(arg, out var n) ? n : 390000;
        var pixels = new byte[1920 * 1080 * 4];
        var random = new Random(0xBEEF);
        random.NextBytes(pixels);

        // distance 序列：PhotoLike 判定流平均 14613、跨多个 tile 行；chunk 平均 16
        var distances = new int[copies];
        var chunks = new int[copies];
        for (var i = 0; i < copies; i++)
        {
            distances[i] = 8000 + random.Next(13226); // 8000..21225，均值约 14613
            chunks[i] = 8 + random.Next(18); // 8..25，均值约 16.5
        }

        // 对拍：两侧输出缓冲必须一致（拷贝语义相同）
        var dstA = new byte[pixels.Length];
        var dstB = new byte[pixels.Length];
        Array.Copy(pixels, dstA, pixels.Length);
        Array.Copy(pixels, dstB, pixels.Length);
        RunA(dstA, distances, chunks, copies);
        RunB(dstB, distances, chunks, copies);
        var mismatch = 0;
        for (var i = 0; i < dstA.Length; i++)
        {
            if (dstA[i] != dstB[i]) mismatch++;
        }
        Console.WriteLine($"产物对拍：{mismatch} / {dstA.Length} 处不一致（须为 0）");
        if (mismatch != 0) return 1;

        for (var i = 0; i < 3; i++)
        {
            RunA(dstA, distances, chunks, copies);
            RunB(dstB, distances, chunks, copies);
        }

        const int Rounds = 24;
        var aTimes = new double[Rounds];
        var bTimes = new double[Rounds];
        for (var r = 0; r < Rounds; r++)
        {
            if ((r & 1) == 0)
            {
                aTimes[r] = Time(() => RunA(dstA, distances, chunks, copies));
                bTimes[r] = Time(() => RunB(dstB, distances, chunks, copies));
            }
            else
            {
                bTimes[r] = Time(() => RunB(dstB, distances, chunks, copies));
                aTimes[r] = Time(() => RunA(dstA, distances, chunks, copies));
            }
        }

        var aMed = Median(Tail(aTimes));
        var bMed = Median(Tail(bTimes));
        Console.WriteLine($"A（无 prefetch）：{aMed:F3} ms（{copies} 次拷贝）");
        Console.WriteLine($"B（Prefetch0 下一块源）：{bMed:F3} ms");
        Console.WriteLine($"B/A = {bMed / aMed:F4}");
        return 0;
    }

    private static void RunA(byte[] pixels, int[] distances, int[] chunks, int copies)
    {
        var position = 1 << 20; // 起始目标位置（避开前 1 MB）
        ref var pixBase = ref System.Runtime.InteropServices.MemoryMarshal.GetArrayDataReference(pixels);
        for (var i = 0; i < copies; i++)
        {
            var distance = distances[i];
            var chunk = Math.Min(chunks[i], (pixels.Length - position) / 4 * 4);
            if (chunk <= 0) { position = 1 << 20; continue; }

            ref var srcRef = ref System.Runtime.CompilerServices.Unsafe.Add(ref pixBase, position - distance);
            ref var dstRef = ref System.Runtime.CompilerServices.Unsafe.Add(ref pixBase, position);
            var c = 0;
            for (; c + 8 <= chunk; c += 8)
            {
                Vector256.StoreUnsafe(Vector256.LoadUnsafe(ref srcRef, (nuint)c), ref dstRef, (nuint)c);
            }

            for (; c < chunk; c++)
            {
                System.Runtime.CompilerServices.Unsafe.Add(ref dstRef, c) = System.Runtime.CompilerServices.Unsafe.Add(ref srcRef, c);
            }

            position += chunk;
            if (position + 22000 > pixels.Length) position = 1 << 20;
        }
    }

    private static void RunB(byte[] pixels, int[] distances, int[] chunks, int copies)
    {
        var position = 1 << 20;
        ref var pixBase = ref System.Runtime.InteropServices.MemoryMarshal.GetArrayDataReference(pixels);
        for (var i = 0; i < copies; i++)
        {
            var distance = distances[i];
            var chunk = Math.Min(chunks[i], (pixels.Length - position) / 4 * 4);
            if (chunk <= 0) { position = 1 << 20; continue; }

            ref var srcRef = ref System.Runtime.CompilerServices.Unsafe.Add(ref pixBase, position - distance);
            ref var dstRef = ref System.Runtime.CompilerServices.Unsafe.Add(ref pixBase, position);
            // 预取下一块源行（当前块拷贝期间提前发起）
            if (i + 1 < copies)
            {
                var nextDistance = distances[i + 1];
                var nextChunk = Math.Min(chunks[i + 1], (pixels.Length - position - chunk) / 4 * 4);
                if (nextChunk > 0 && position + chunk - nextDistance >= 0)
                {
                    unsafe
                    {
                        Sse.Prefetch0(System.Runtime.CompilerServices.Unsafe.AsPointer(
                            ref System.Runtime.CompilerServices.Unsafe.Add(ref pixBase, position + chunk - nextDistance)));
                    }
                }
            }

            var c = 0;
            for (; c + 8 <= chunk; c += 8)
            {
                Vector256.StoreUnsafe(Vector256.LoadUnsafe(ref srcRef, (nuint)c), ref dstRef, (nuint)c);
            }

            for (; c < chunk; c++)
            {
                System.Runtime.CompilerServices.Unsafe.Add(ref dstRef, c) = System.Runtime.CompilerServices.Unsafe.Add(ref srcRef, c);
            }

            position += chunk;
            if (position + 22000 > pixels.Length) position = 1 << 20;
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
