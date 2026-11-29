// IDCT「Span<Vector256> 栈数组 → 具名局部」SROA A/B（2026-11-30 /goal 轮）。
//
// 背景：IdctVector.Transform 用 `Span<Vector256<int>> v = stackalloc [8]` 承载两趟蝶形与
// 两次转置的中间态。stackalloc 的 Span 元素访问不走 JIT SROA（指针逃逸分析保守），
// 每趟 8 读 + 8 写 32 B 栈访问，全程 4×16 = 64 次 L1 栈往返/块。
// B 版把 8 个中间态提为具名局部（ref Vector256 参数 + AggressiveInlining 辅助方法），
// 由 JIT 局部寄存器分配接管，目标消掉这 64 次栈往返（「全寄存器操作」候选）。
//
// A：现实现 IdctVector.Transform（Span 栈数组）。
// B：TransformSroa（具名局部，运算序列与现实现逐指令同构）。
// 同进程交替 24 轮取末 6 轮中位；两侧产物逐字节一致是前置条件。
//
// 用法：--kernel idct-sroa-ab [<块数>]，缺省 4096
using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using ImgCs.Codecs.Jpeg.Kernels;

namespace ImgCs.Benchmarks;

internal static class IdctSroaAbProbe
{
    public static int Run(string? arg)
    {
        if (!IdctVector.IsSupported)
        {
            Console.WriteLine("本机不支持 AVX2");
            return 0;
        }

        var blocks = arg is not null && int.TryParse(arg, out var n) ? n : 4096;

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
            for (var b = 0; b < blocks; b++)
            {
                TransformSroa(coefficients.AsSpan(b * 64, 64), dst.AsSpan(b * 64, 64));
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
        Console.WriteLine($"A（Span 栈数组）：{aMed:F3} ms（{blocks} 块）");
        Console.WriteLine($"B（具名局部 SROA）：{bMed:F3} ms");
        Console.WriteLine($"B/A = {bMed / aMed:F4}");
        return 0;
    }

    private const int ConstBits = 13;
    private const int Pass1Bits = 2;
    private const int OutputShift = ConstBits + Pass1Bits + 3;

    /// <summary>B 版：8 个中间态全程具名局部，辅助方法走 ref 参数（AggressiveInlining 后 JIT 可 SROA）。</summary>
    private static void TransformSroa(ReadOnlySpan<int> coefficients, Span<byte> destination)
    {
        var rows = System.Runtime.InteropServices.MemoryMarshal.Cast<int, Vector256<int>>(coefficients[..64]);
        var f0 = rows[0];
        var f1 = rows[1];
        var f2 = rows[2];
        var f3 = rows[3];
        var f4 = rows[4];
        var f5 = rows[5];
        var f6 = rows[6];
        var f7 = rows[7];

        ButterfliesLocal(ref f0, ref f1, ref f2, ref f3, ref f4, ref f5, ref f6, ref f7, ConstBits - Pass1Bits);
        TransposeLocal(ref f0, ref f1, ref f2, ref f3, ref f4, ref f5, ref f6, ref f7);
        ButterfliesLocal(ref f0, ref f1, ref f2, ref f3, ref f4, ref f5, ref f6, ref f7, 0);
        TransposeLocal(ref f0, ref f1, ref f2, ref f3, ref f4, ref f5, ref f6, ref f7);

        var rounding = Vector256.Create(1 << (OutputShift - 1));
        var offset = Vector256.Create(128);
        var max = Vector256.Create(255);
        var zero = Vector256<int>.Zero;
        StoreRow(destination, 0, f0, rounding, offset, max, zero);
        StoreRow(destination, 8, f1, rounding, offset, max, zero);
        StoreRow(destination, 16, f2, rounding, offset, max, zero);
        StoreRow(destination, 24, f3, rounding, offset, max, zero);
        StoreRow(destination, 32, f4, rounding, offset, max, zero);
        StoreRow(destination, 40, f5, rounding, offset, max, zero);
        StoreRow(destination, 48, f6, rounding, offset, max, zero);
        StoreRow(destination, 56, f7, rounding, offset, max, zero);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void StoreRow(Span<byte> destination, int offset, Vector256<int> value, Vector256<int> rounding, Vector256<int> pixelOffset, Vector256<int> max, Vector256<int> zero)
    {
        var shifted = Vector256.ShiftRightArithmetic(value + rounding, OutputShift) + pixelOffset;
        var clamped = Vector256.Min(Vector256.Max(shifted, zero), max);
        BinaryPrimitives.WriteUInt64LittleEndian(destination.Slice(offset, 8), Pack8(clamped));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ButterfliesLocal(
        ref Vector256<int> f0, ref Vector256<int> f1, ref Vector256<int> f2, ref Vector256<int> f3,
        ref Vector256<int> f4, ref Vector256<int> f5, ref Vector256<int> f6, ref Vector256<int> f7, int descaleShift)
    {
        var c0541 = Vector256.Create(4433);
        var c0765 = Vector256.Create(6270);
        var c1847 = Vector256.Create(15137);
        var c1175 = Vector256.Create(9633);
        var c0298 = Vector256.Create(2446);
        var c2053 = Vector256.Create(16819);
        var c3072 = Vector256.Create(25172);
        var c1501 = Vector256.Create(12299);
        var c0899 = Vector256.Create(7373);
        var c2562 = Vector256.Create(20995);
        var c1961 = Vector256.Create(16069);
        var c0390 = Vector256.Create(3196);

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
    private static Vector256<int> Descale(Vector256<int> value, int shift)
        => Vector256.ShiftRightArithmetic(value + Vector256.Create(1 << (shift - 1)), shift);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void TransposeLocal(
        ref Vector256<int> m0, ref Vector256<int> m1, ref Vector256<int> m2, ref Vector256<int> m3,
        ref Vector256<int> m4, ref Vector256<int> m5, ref Vector256<int> m6, ref Vector256<int> m7)
    {
        var t0 = Avx2.UnpackLow(m0, m1);
        var t1 = Avx2.UnpackHigh(m0, m1);
        var t2 = Avx2.UnpackLow(m2, m3);
        var t3 = Avx2.UnpackHigh(m2, m3);
        var t4 = Avx2.UnpackLow(m4, m5);
        var t5 = Avx2.UnpackHigh(m4, m5);
        var t6 = Avx2.UnpackLow(m6, m7);
        var t7 = Avx2.UnpackHigh(m6, m7);

        var u0 = Avx.UnpackLow(t0.AsDouble(), t2.AsDouble()).AsInt32();
        var u1 = Avx.UnpackHigh(t0.AsDouble(), t2.AsDouble()).AsInt32();
        var u2 = Avx.UnpackLow(t1.AsDouble(), t3.AsDouble()).AsInt32();
        var u3 = Avx.UnpackHigh(t1.AsDouble(), t3.AsDouble()).AsInt32();
        var u4 = Avx.UnpackLow(t4.AsDouble(), t6.AsDouble()).AsInt32();
        var u5 = Avx.UnpackHigh(t4.AsDouble(), t6.AsDouble()).AsInt32();
        var u6 = Avx.UnpackLow(t5.AsDouble(), t7.AsDouble()).AsInt32();
        var u7 = Avx.UnpackHigh(t5.AsDouble(), t7.AsDouble()).AsInt32();

        m0 = Vector256.Create(u0.GetLower(), u4.GetLower());
        m1 = Vector256.Create(u1.GetLower(), u5.GetLower());
        m2 = Vector256.Create(u2.GetLower(), u6.GetLower());
        m3 = Vector256.Create(u3.GetLower(), u7.GetLower());
        m4 = Vector256.Create(u0.GetUpper(), u4.GetUpper());
        m5 = Vector256.Create(u1.GetUpper(), u5.GetUpper());
        m6 = Vector256.Create(u2.GetUpper(), u6.GetUpper());
        m7 = Vector256.Create(u3.GetUpper(), u7.GetUpper());
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong Pack8(Vector256<int> value)
    {
        var lo = Vector128.Narrow(value.GetLower(), value.GetUpper());
        var bytes = Vector128.Narrow(lo, lo);
        return bytes.AsUInt64().GetElement(0);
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
