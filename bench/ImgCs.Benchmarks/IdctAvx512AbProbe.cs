// IDCT 2 块 × Vector512 A/B（2026-11-30 架构级候选 J-N5）。
//
// 背景：本机 Zen4 支持 AVX-512F/BW/DQ/VBMI2（cpuinfo 探针证实），且 Zen4 无显著
// AVX-512 降频、512 位算术吞吐与 2×256 位等效（前端发射槽减半）。IDCT 是算术密集
// （蝶形乘加主体）+ shuffle 中等（转置 unpack）的混合：512 位化后蝶形指令数减半、
// 转置 unpack 为 per-128-lane 语义（两块数据在段间不串），32 个 ZMM 寄存器容纳
// 2 块的 8 个中间态（16 ZMM + 常量）。
//
// A：现实现（J-N4 SROA，Vector256 8 列单块）。
// B：2 块一批 Vector512（lane 0-7 = 块 A 的 8 列、lane 8-15 = 块 B 的 8 列，
//   蝶形对两块同时运算；转置用 512 位 unpack，语义与 256 位版逐 lane 一致）。
// 同进程交替 24 轮取末 6 轮中位；两侧产物逐字节一致是前置条件。
//
// 用法：--kernel idct-avx512-ab [<块数>]，缺省 4096
using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using ImgCs.Codecs.Jpeg.Kernels;

namespace ImgCs.Benchmarks;

internal static class IdctAvx512AbProbe
{
    public static int Run(string? arg)
    {
        if (!IdctVector.IsSupported)
        {
            Console.WriteLine("本机不支持 AVX2");
            return 0;
        }

        if (!Avx512F.IsSupported)
        {
            Console.WriteLine("本机不支持 AVX-512F");
            return 0;
        }

        var blocks = arg is not null && int.TryParse(arg, out var n) ? n : 4096;
        blocks -= blocks % 2;
        var pairs = blocks / 2;

        var coefficients = new int[blocks * 64];
        var random = new Random(0xBEEF);
        for (var b = 0; b < blocks; b++)
        {
            var block = coefficients.AsSpan(b * 64, 64);
            block.Clear();
            block[0] = random.Next(-1024, 1024);
            var nonzero = random.Next(3, 20);
            for (var i = 0; i < nonzero; i++) block[random.Next(1, 64)] = random.Next(-256, 256);
        }

        var outputA = new byte[blocks * 64];
        var outputB = new byte[blocks * 64];

        void RunA(byte[] dst)
        {
            for (var b = 0; b < blocks; b++)
            {
                IdctVector.Transform(coefficients.AsSpan(b * 64, 64), dst.AsSpan(b * 64, 64), 0, 8);
            }
        }

        void RunB(byte[] dst)
        {
            for (var p = 0; p < pairs; p++)
            {
                TransformPair512(coefficients.AsSpan(p * 128, 128), dst.AsSpan(p * 128, 128));
            }
        }

        RunA(outputA);
        RunB(outputB);
        var mismatch = 0;
        for (var i = 0; i < outputA.Length; i++)
        {
            if (outputA[i] != outputB[i]) mismatch++;
        }
        Console.WriteLine($"产物对拍：{mismatch} / {outputA.Length} 处不一致（须为 0）");
        if (mismatch != 0) return 1;

        for (var i = 0; i < 3; i++)
        {
            RunA(outputA);
            RunB(outputB);
        }

        const int Rounds = 24;
        var aTimes = new double[Rounds];
        var bTimes = new double[Rounds];
        for (var r = 0; r < Rounds; r++)
        {
            if ((r & 1) == 0)
            {
                aTimes[r] = Time(() => RunA(outputA));
                bTimes[r] = Time(() => RunB(outputB));
            }
            else
            {
                bTimes[r] = Time(() => RunB(outputB));
                aTimes[r] = Time(() => RunA(outputA));
            }
        }

        var aMed = Median(Tail(aTimes));
        var bMed = Median(Tail(bTimes));
        Console.WriteLine($"A（Vector256 单块，J-N4）：{aMed:F3} ms（{blocks} 块）");
        Console.WriteLine($"B（Vector512 双块）：{bMed:F3} ms");
        Console.WriteLine($"B/A = {bMed / aMed:F4}");
        return 0;
    }

    private const int ConstBits = 13;
    private const int Pass1Bits = 2;
    private const int OutputShift = ConstBits + Pass1Bits + 3;

    /// <summary>两块一批：coeffs 128 个 int（块 A 前 64 + 块 B 后 64），输出 128 字节。</summary>
    private static void TransformPair512(ReadOnlySpan<int> coeffs, Span<byte> destination)
    {
        // 每行 ZMM = [块 A 行 r（lane 0-7）| 块 B 行 r（lane 8-15）]：两块同行的 8 列拼成一个 512
        var rowsA = MemoryMarshal.Cast<int, Vector256<int>>(coeffs[..64]);
        var rowsB = MemoryMarshal.Cast<int, Vector256<int>>(coeffs.Slice(64, 64));
        var f0 = Vector512.Create(rowsA[0], rowsB[0]);
        var f1 = Vector512.Create(rowsA[1], rowsB[1]);
        var f2 = Vector512.Create(rowsA[2], rowsB[2]);
        var f3 = Vector512.Create(rowsA[3], rowsB[3]);
        var f4 = Vector512.Create(rowsA[4], rowsB[4]);
        var f5 = Vector512.Create(rowsA[5], rowsB[5]);
        var f6 = Vector512.Create(rowsA[6], rowsB[6]);
        var f7 = Vector512.Create(rowsA[7], rowsB[7]);

        Butterflies512(ref f0, ref f1, ref f2, ref f3, ref f4, ref f5, ref f6, ref f7, ConstBits - Pass1Bits);
        Transpose512(ref f0, ref f1, ref f2, ref f3, ref f4, ref f5, ref f6, ref f7);
        Butterflies512(ref f0, ref f1, ref f2, ref f3, ref f4, ref f5, ref f6, ref f7, 0);
        Transpose512(ref f0, ref f1, ref f2, ref f3, ref f4, ref f5, ref f6, ref f7);

        var rounding = Vector512.Create(1 << (OutputShift - 1));
        var offset = Vector512.Create(128);
        var max = Vector512.Create(255);
        var zero = Vector512<int>.Zero;
        StorePair(destination, 0, f0, rounding, offset, max, zero);
        StorePair(destination, 8, f1, rounding, offset, max, zero);
        StorePair(destination, 16, f2, rounding, offset, max, zero);
        StorePair(destination, 24, f3, rounding, offset, max, zero);
        StorePair(destination, 32, f4, rounding, offset, max, zero);
        StorePair(destination, 40, f5, rounding, offset, max, zero);
        StorePair(destination, 48, f6, rounding, offset, max, zero);
        StorePair(destination, 56, f7, rounding, offset, max, zero);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void StorePair(Span<byte> destination, int rowOffset, Vector512<int> value, Vector512<int> rounding, Vector512<int> pixelOffset, Vector512<int> max, Vector512<int> zero)
    {
        var shifted = Vector512.ShiftRightArithmetic(value + rounding, OutputShift) + pixelOffset;
        var clamped = Vector512.Min(Vector512.Max(shifted, zero), max);
        // 低 256 = 块 A 的 8 列、高 256 = 块 B 的 8 列，各自 Narrow 成 8 字节写回两块
        var lo = clamped.GetLower();
        var hi = clamped.GetUpper();
        WriteBlockRow(destination, rowOffset, lo);
        WriteBlockRow(destination, 64 + rowOffset, hi);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteBlockRow(Span<byte> destination, int offset, Vector256<int> value)
    {
        var lo = Vector128.Narrow(value.GetLower(), value.GetUpper());
        var bytes = Vector128.Narrow(lo, lo);
        BinaryPrimitives.WriteUInt64LittleEndian(destination.Slice(offset, 8), bytes.AsUInt64().GetElement(0));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Butterflies512(
        ref Vector512<int> f0, ref Vector512<int> f1, ref Vector512<int> f2, ref Vector512<int> f3,
        ref Vector512<int> f4, ref Vector512<int> f5, ref Vector512<int> f6, ref Vector512<int> f7, int descaleShift)
    {
        var c0541 = Vector512.Create(4433);
        var c0765 = Vector512.Create(6270);
        var c1847 = Vector512.Create(15137);
        var c1175 = Vector512.Create(9633);
        var c0298 = Vector512.Create(2446);
        var c2053 = Vector512.Create(16819);
        var c3072 = Vector512.Create(25172);
        var c1501 = Vector512.Create(12299);
        var c0899 = Vector512.Create(7373);
        var c2562 = Vector512.Create(20995);
        var c1961 = Vector512.Create(16069);
        var c0390 = Vector512.Create(3196);

        var z1 = (f2 + f6) * c0541;
        var tmp2 = z1 + f6 * -c1847;
        var tmp3 = z1 + f2 * c0765;
        var tmp0 = (f0 + f4) << ConstBits;
        var tmp1 = (f0 - f4) << ConstBits;
        var tmp10 = tmp0 + tmp3;
        var tmp13 = tmp0 - tmp3;
        var tmp11 = tmp1 + tmp2;
        var tmp12 = tmp1 - tmp2;

        var t0 = f7;
        var t1 = f5;
        var t2 = f3;
        var t3 = f1;
        var u1 = t0 + t3;
        var u2 = t1 + t2;
        var u3 = t0 + t2;
        var u4 = t1 + t3;
        var u5 = (u3 + u4) * c1175;

        t0 *= c0298;
        t1 *= c2053;
        t2 *= c3072;
        t3 *= c1501;
        u1 *= -c0899;
        u2 *= -c2562;
        u3 *= -c1961;
        u4 *= -c0390;
        u3 += u5;
        u4 += u5;
        t0 += u1 + u3;
        t1 += u2 + u4;
        t2 += u2 + u3;
        t3 += u1 + u4;

        if (descaleShift > 0)
        {
            f0 = Descale(tmp10 + t3, descaleShift);
            f7 = Descale(tmp10 - t3, descaleShift);
            f1 = Descale(tmp11 + t2, descaleShift);
            f6 = Descale(tmp11 - t2, descaleShift);
            f2 = Descale(tmp12 + t1, descaleShift);
            f5 = Descale(tmp12 - t1, descaleShift);
            f3 = Descale(tmp13 + t0, descaleShift);
            f4 = Descale(tmp13 - t0, descaleShift);
        }
        else
        {
            f0 = tmp10 + t3;
            f7 = tmp10 - t3;
            f1 = tmp11 + t2;
            f6 = tmp11 - t2;
            f2 = tmp12 + t1;
            f5 = tmp12 - t1;
            f3 = tmp13 + t0;
            f4 = tmp13 - t0;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<int> Descale(Vector512<int> value, int shift)
        => Vector512.ShiftRightArithmetic(value + Vector512.Create(1 << (shift - 1)), shift);

    /// <summary>8×8 int32 转置（512 位）：unpack 为 per-128-lane 语义，两块在段间不串。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Transpose512(
        ref Vector512<int> m0, ref Vector512<int> m1, ref Vector512<int> m2, ref Vector512<int> m3,
        ref Vector512<int> m4, ref Vector512<int> m5, ref Vector512<int> m6, ref Vector512<int> m7)
    {
        var t0 = Avx512F.UnpackLow(m0, m1);
        var t1 = Avx512F.UnpackHigh(m0, m1);
        var t2 = Avx512F.UnpackLow(m2, m3);
        var t3 = Avx512F.UnpackHigh(m2, m3);
        var t4 = Avx512F.UnpackLow(m4, m5);
        var t5 = Avx512F.UnpackHigh(m4, m5);
        var t6 = Avx512F.UnpackLow(m6, m7);
        var t7 = Avx512F.UnpackHigh(m6, m7);

        var u0 = Avx512F.UnpackLow(t0.AsDouble(), t2.AsDouble()).AsInt32();
        var u1 = Avx512F.UnpackHigh(t0.AsDouble(), t2.AsDouble()).AsInt32();
        var u2 = Avx512F.UnpackLow(t1.AsDouble(), t3.AsDouble()).AsInt32();
        var u3 = Avx512F.UnpackHigh(t1.AsDouble(), t3.AsDouble()).AsInt32();
        var u4 = Avx512F.UnpackLow(t4.AsDouble(), t6.AsDouble()).AsInt32();
        var u5 = Avx512F.UnpackHigh(t4.AsDouble(), t6.AsDouble()).AsInt32();
        var u6 = Avx512F.UnpackLow(t5.AsDouble(), t7.AsDouble()).AsInt32();
        var u7 = Avx512F.UnpackHigh(t5.AsDouble(), t7.AsDouble()).AsInt32();

        // 512 位合并：每列的构造精确对应 256 位版（块A 用 u 的低 256、块B 用高 256，各做一遍 256 合并）
        m0 = Col512(u0, u4, hi: false);
        m1 = Col512(u1, u5, hi: false);
        m2 = Col512(u2, u6, hi: false);
        m3 = Col512(u3, u7, hi: false);
        m4 = Col512(u0, u4, hi: true);
        m5 = Col512(u1, u5, hi: true);
        m6 = Col512(u2, u6, hi: true);
        m7 = Col512(u3, u7, hi: true);
    }

    /// <summary>列合并：hi=false 取 u 的低 128（列 0-3）、hi=true 取高 128（列 4-7），与 256 位版逐 lane 同构。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<int> Col512(Vector512<int> x, Vector512<int> y, bool hi)
    {
        var xa = x.GetLower();
        var ya = y.GetLower();
        var xb = x.GetUpper();
        var yb = y.GetUpper();
        var blockA = Vector256.Create(hi ? xa.GetUpper() : xa.GetLower(), hi ? ya.GetUpper() : ya.GetLower());
        var blockB = Vector256.Create(hi ? xb.GetUpper() : xb.GetLower(), hi ? yb.GetUpper() : yb.GetLower());
        return Vector512.Create(blockA, blockB);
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
