// JPEG enc 熵段符号生成「SIMD 非零掩码」A/B（2026-11-30 /goal 第五轮，JE-N2 实测级）。
//
// 背景：EncodeBlock 的 AC 循环按 zigzag 序逐系数 `block[zz[k]]` 间接 load + `==0` 分支，63 次/块。
// JE-N2 吞吐计算（0.6 周期/迭代）判已达 4-wide 上限，但未经 A/B 实测。本探针分离验证：
//   A：现形态（zigzag 间接 int load + cmp + 分支）
//   B：8 次 Vector256 比较 → 64 位自然序掩码 → 按 zigzag 序预展开为 64 字节 0/1 掩码
//      → 主循环 `mask[k]` 字节 test 代替 int load+cmp；非零位置仍需 `block[zz[k]]` 取值
// 两侧产出的 (code, len) 序列逐项一致是前置条件。
//
// 用法：--kernel jpeg-enc-mask-ab <块数>，缺省 32768
using System;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using ImgCs.Codecs.Jpeg;
using ImgCs.Codecs.Jpeg.Kernels;

namespace ImgCs.Benchmarks;

internal static class JpegEncMaskAbProbe
{
    public static int Run(string? arg)
    {
        if (!Avx2.IsSupported)
        {
            Console.WriteLine("本机不支持 AVX2");
            return 0;
        }

        var blocks = arg is not null && int.TryParse(arg, out var n) ? n : 32768;
        var source = new int[blocks * 64];
        var random = new Random(0xBEEF);
        // 模拟量化后系数：非零占比约 45%（UiLow 判定口径），幅值小
        for (var b = 0; b < blocks; b++)
        {
            var block = source.AsSpan(b * 64, 64);
            block.Clear();
            for (var i = 1; i < 64; i++)
            {
                if (random.Next(100) < 45) block[i] = random.Next(-16, 17);
            }
        }

        var codesA = new int[blocks * 64];
        var lensA = new byte[blocks * 64];
        var codesB = new int[blocks * 64];
        var lensB = new byte[blocks * 64];
        var countsA = new int[blocks];
        var countsB = new int[blocks];

        ScanAll(source, blocks, codesA, lensA, countsA, masked: false);
        ScanAll(source, blocks, codesB, lensB, countsB, masked: true);

        var mismatch = 0;
        for (var b = 0; b < blocks; b++)
        {
            if (countsA[b] != countsB[b]) { mismatch++; continue; }
            var o = b * 64;
            for (var i = 0; i < countsA[b]; i++)
            {
                if (codesA[o + i] != codesB[o + i] || lensA[o + i] != lensB[o + i]) { mismatch++; break; }
            }
        }

        Console.WriteLine($"产物对拍（{blocks} 块，(code,len) 序列）：{mismatch} 块不一致（须为 0）");
        if (mismatch != 0) return 1;

        const int Rounds = 24;
        var aTimes = new double[Rounds];
        var bTimes = new double[Rounds];
        long sink = 0;
        for (var r = 0; r < Rounds; r++)
        {
            if ((r & 1) == 0)
            {
                aTimes[r] = Time(() => sink += Loop(source, blocks, codesA, lensA, countsA, masked: false));
                bTimes[r] = Time(() => sink += Loop(source, blocks, codesB, lensB, countsB, masked: true));
            }
            else
            {
                bTimes[r] = Time(() => sink += Loop(source, blocks, codesB, lensB, countsB, masked: true));
                aTimes[r] = Time(() => sink += Loop(source, blocks, codesA, lensA, countsA, masked: false));
            }
        }

        var aMed = Median(Tail(aTimes));
        var bMed = Median(Tail(bTimes));
        Console.WriteLine($"A（zigzag 间接 load + cmp）：{aMed:F3} ms（{blocks} 块，sink {sink}）");
        Console.WriteLine($"B（SIMD 掩码字节 test）：{bMed:F3} ms");
        Console.WriteLine($"B/A = {bMed / aMed:F4}");
        return 0;
    }

    private static long Loop(int[] source, int blocks, int[] codes, byte[] lens, int[] counts, bool masked)
    {
        ScanAll(source, blocks, codes, lens, counts, masked);
        long sum = 0;
        for (var b = 0; b < blocks; b++) sum += counts[b];
        return sum;
    }

    private static void ScanAll(int[] source, int blocks, int[] codes, byte[] lens, int[] counts, bool masked)
    {
        var zz = ZigZag.ToNatural;
        var maskBytes = new byte[64];
        for (var b = 0; b < blocks; b++)
        {
            var block = source.AsSpan(b * 64, 64);
            var codesOut = codes.AsSpan(b * 64, 64);
            var lensOut = lens.AsSpan(b * 64, 64);
            counts[b] = masked
                ? ScanMasked(block, zz, codesOut, lensOut, maskBytes)
                : ScanScalar(block, zz, codesOut, lensOut);
        }
    }

    /// <summary>A：现形态的 AC 符号生成（简化为只产 size 与 run，不查 Huffman 表，A/B 同形态）。</summary>
    private static int ScanScalar(ReadOnlySpan<int> block, ReadOnlySpan<byte> zz, Span<int> codes, Span<byte> lens)
    {
        var count = 0;
        var run = 0;
        for (var zigzag = 1; zigzag < 64; zigzag++)
        {
            var value = block[zz[zigzag]];
            if (value == 0)
            {
                run++;
                continue;
            }

            var size = value == 0 ? 0 : BitOperations.Log2((uint)Math.Abs(value)) + 1;
            codes[count] = (run << 4) | size;
            lens[count] = (byte)size;
            count++;
            run = 0;
        }

        return count;
    }

    /// <summary>B：SIMD 掩码预计算（BMI2 pext 提取每 int 的零标志），主循环按字节 test 分支。</summary>
    private static int ScanMasked(ReadOnlySpan<int> block, ReadOnlySpan<byte> zz, Span<int> codes, Span<byte> lens, Span<byte> maskBytes)
    {
        // 64 位自然序非零掩码：MoveMask 每 int 4 位（全 FF→4 个 1），pext 取每 4 位最低位
        const uint fourBitMask = 0x11111111u;
        ulong mask = 0;
        ref var b0 = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(block);
        for (var i = 0; i < 64; i += 8)
        {
            var v = Vector256.LoadUnsafe(ref b0, (nuint)i);
            var nz = Vector256.Equals(v, Vector256<int>.Zero);
            var m = (uint)Avx2.MoveMask(nz.AsByte());
            // pext 提取每 4 位的最低位 → 8 位（1 = 该 int 为零）
            var zeroFlags = Bmi2.ParallelBitExtract(m, fourBitMask);
            mask |= (ulong)(~zeroFlags & 0xFFu) << i;
        }

        // 按 zigzag 序预展开为字节掩码
        for (var k = 0; k < 64; k++) maskBytes[k] = (byte)((mask >> zz[k]) & 1);

        var count = 0;
        var run = 0;
        for (var zigzag = 1; zigzag < 64; zigzag++)
        {
            if (maskBytes[zigzag] == 0)
            {
                run++;
                continue;
            }

            var value = block[zz[zigzag]];
            var size = BitOperations.Log2((uint)Math.Abs(value)) + 1;
            codes[count] = (run << 4) | size;
            lens[count] = (byte)size;
            count++;
            run = 0;
        }

        return count;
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
