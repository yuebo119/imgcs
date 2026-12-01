// IDCT 列向量化（8 列并行，Vector256 主路径；不支持 AVX2 时回退标量 Loeffler）。
//
// kernel: jpeg.idct.vector
// falsified: BL-1 BL-136
//
// 与 FastIdct 的关系：两者是同一 Loeffler 整数蝶形，区别在并行维度。
// FastIdct 一次算 1 块（16 次标量蝶形，8 列 × 2 趟）；本实现一次算 1 块的 8 列
// （每趟 1 次向量蝶形，向量通道 = 矩阵列，8 列的数据依赖完全相同）。
//
// 数值形态与 FastIdct 逐字节一致（同一组定点常量、同一 Descale 位置：只在一趟后与出口各一次），
// 由 --kernel idct-vec 的 4096 块对拍锁定。
//
// 2026-11-30 SROA 化（/goal 轮「全寄存器操作」候选，idct-sroa-ab 沙盒 A/B 实测）：
// 原形态用 `Span<Vector256<int>> v = stackalloc [8]` 承载两趟蝶形与两次转置中间态。
// stackalloc 的 Span 元素访问不走 JIT SROA（指针逃逸分析保守），每趟 8 读 + 8 写 32 B
// 栈访问，全程 4×16 = 64 次 L1 栈往返/块。改为 8 个具名局部（ref Vector256 参数 +
// AggressiveInlining 辅助方法，JIT 内联后由局部寄存器分配接管）后：
// 4096 块同进程交替 24 轮末 6 轮中位 **1.032 → 0.460 ms（2.25×）**，产物逐字节一致。
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using ImgCs.Core.Simd;

namespace ImgCs.Codecs.Jpeg.Kernels;

internal static class IdctVector
{
    private const int ConstBits = 13;
    private const int Pass1Bits = 2;
    private const int OutputShift = ConstBits + Pass1Bits + 3;

    /// <summary>是否走向量路径：AVX2 提供 8×8 int32 转置所需的 64 位粒度交错。</summary>
    internal static bool IsSupported => SimdCaps.Avx2;

    /// <summary>与 FastIdct.Transform 同签名、同输出。</summary>
    public static void Transform(ReadOnlySpan<int> coefficients, Span<byte> destination, int destinationOffset, int stride)
    {
        // 8 个中间态全程具名局部（SROA）：不再经 stackalloc Span 栈数组中转
        var rows = MemoryMarshal.Cast<int, Vector256<int>>(coefficients[..64]);
        var f0 = rows[0];
        var f1 = rows[1];
        var f2 = rows[2];
        var f3 = rows[3];
        var f4 = rows[4];
        var f5 = rows[5];
        var f6 = rows[6];
        var f7 = rows[7];

        Butterflies(ref f0, ref f1, ref f2, ref f3, ref f4, ref f5, ref f6, ref f7, ConstBits - Pass1Bits);
        Transpose(ref f0, ref f1, ref f2, ref f3, ref f4, ref f5, ref f6, ref f7);
        Butterflies(ref f0, ref f1, ref f2, ref f3, ref f4, ref f5, ref f6, ref f7, descaleShift: 0);
        Transpose(ref f0, ref f1, ref f2, ref f3, ref f4, ref f5, ref f6, ref f7);

        var rounding = Vector256.Create(1 << (OutputShift - 1));
        var offset = Vector256.Create(128);
        var max = Vector256.Create(255);
        var zero = Vector256<int>.Zero;
        StoreRow(destination, destinationOffset, stride, 0, f0, rounding, offset, max, zero);
        StoreRow(destination, destinationOffset, stride, 1, f1, rounding, offset, max, zero);
        StoreRow(destination, destinationOffset, stride, 2, f2, rounding, offset, max, zero);
        StoreRow(destination, destinationOffset, stride, 3, f3, rounding, offset, max, zero);
        StoreRow(destination, destinationOffset, stride, 4, f4, rounding, offset, max, zero);
        StoreRow(destination, destinationOffset, stride, 5, f5, rounding, offset, max, zero);
        StoreRow(destination, destinationOffset, stride, 6, f6, rounding, offset, max, zero);
        StoreRow(destination, destinationOffset, stride, 7, f7, rounding, offset, max, zero);
    }

    /// <summary>
    /// 反量化融合版（JP-N1，2026-11-30）：入口 8 行装载后各乘一行量化向量（natural 序），
    /// 省掉 progressive 末遍重建中 Dequantize 的 8 次 32 B store + Transform 的 8 次 32 B load
    /// （256 B/块 L1 往返）。乘法次数与分步形态相同（8 次 vpmulld），寄存器压力不变
    /// （f0-f7 本来就驻留）。与 Dequantize + Transform 逐字节一致。
    /// </summary>
    public static void TransformDequant(ReadOnlySpan<int> coefficients, ReadOnlySpan<int> quantNatural, Span<byte> destination, int destinationOffset, int stride)
    {
        var rows = MemoryMarshal.Cast<int, Vector256<int>>(coefficients[..64]);
        var qs = MemoryMarshal.Cast<int, Vector256<int>>(quantNatural[..64]);
        var f0 = rows[0] * qs[0];
        var f1 = rows[1] * qs[1];
        var f2 = rows[2] * qs[2];
        var f3 = rows[3] * qs[3];
        var f4 = rows[4] * qs[4];
        var f5 = rows[5] * qs[5];
        var f6 = rows[6] * qs[6];
        var f7 = rows[7] * qs[7];

        Butterflies(ref f0, ref f1, ref f2, ref f3, ref f4, ref f5, ref f6, ref f7, ConstBits - Pass1Bits);
        Transpose(ref f0, ref f1, ref f2, ref f3, ref f4, ref f5, ref f6, ref f7);
        Butterflies(ref f0, ref f1, ref f2, ref f3, ref f4, ref f5, ref f6, ref f7, descaleShift: 0);
        Transpose(ref f0, ref f1, ref f2, ref f3, ref f4, ref f5, ref f6, ref f7);

        var rounding = Vector256.Create(1 << (OutputShift - 1));
        var offset = Vector256.Create(128);
        var max = Vector256.Create(255);
        var zero = Vector256<int>.Zero;
        StoreRow(destination, destinationOffset, stride, 0, f0, rounding, offset, max, zero);
        StoreRow(destination, destinationOffset, stride, 1, f1, rounding, offset, max, zero);
        StoreRow(destination, destinationOffset, stride, 2, f2, rounding, offset, max, zero);
        StoreRow(destination, destinationOffset, stride, 3, f3, rounding, offset, max, zero);
        StoreRow(destination, destinationOffset, stride, 4, f4, rounding, offset, max, zero);
        StoreRow(destination, destinationOffset, stride, 5, f5, rounding, offset, max, zero);
        StoreRow(destination, destinationOffset, stride, 6, f6, rounding, offset, max, zero);
        StoreRow(destination, destinationOffset, stride, 7, f7, rounding, offset, max, zero);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void StoreRow(
        Span<byte> destination, int destinationOffset, int stride, int row,
        Vector256<int> value, Vector256<int> rounding, Vector256<int> pixelOffset, Vector256<int> max, Vector256<int> zero)
    {
        var shifted = Vector256.ShiftRightArithmetic(value + rounding, OutputShift) + pixelOffset;
        var clamped = Vector256.Min(Vector256.Max(shifted, zero), max);
        BinaryPrimitives.WriteUInt64LittleEndian(
            destination.Slice(destinationOffset + row * stride, 8), Pack8(clamped));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Butterflies(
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

    /// <summary>8×8 int32 转置：32 位粒度交错取列对，64 位粒度交错排成完整列，再按 128 位 lane 合并。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Transpose(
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

    /// <summary>8 个 int32（0..255）打包成 8 字节，一次 64 位写。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong Pack8(Vector256<int> value)
    {
        var lo = Vector128.Narrow(value.GetLower(), value.GetUpper());
        var bytes = Vector128.Narrow(lo, lo);
        return bytes.AsUInt64().GetElement(0);
    }
}
