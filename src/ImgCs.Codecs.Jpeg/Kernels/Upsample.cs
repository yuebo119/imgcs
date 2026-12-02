// 上采样与色彩转换（T-M1-06）。全部整数实现（ADR-005），三档 SIMD 输出逐字节一致。
// kernel: jpeg.upsample
// falsified: BL-136
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using ImgCs.Core.Simd;

namespace ImgCs.Codecs.Jpeg.Kernels;

internal static class Upsample
{
    /// <summary>按运行时能力选择三档之一（ADR-002）。</summary>
    public static void Horizontal2(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        if (SimdCaps.Avx2) Horizontal2Vector256(source, destination);
        else Horizontal2Vector128(source, destination);
    }

    /// <summary>垂直 2 倍一行，按运行时能力选档。</summary>
    public static void VerticalRow(ReadOnlySpan<byte> above, ReadOnlySpan<byte> current, ReadOnlySpan<byte> below, bool evenRow, Span<byte> destination)
    {
        if (SimdCaps.Avx2) VerticalRowVector256(above, current, below, evenRow, destination);
        else VerticalRowVector128(above, current, below, evenRow, destination);
    }

    /// <summary>
    /// 水平 2 倍三角滤波：out[2i] = (3·s[i] + s[i-1] + 2) >> 2，out[2i+1] = (3·s[i] + s[i+1] + 2) >> 2。
    /// 边界按复制延拓。
    /// </summary>
    public static void Horizontal2Scalar(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        var width = source.Length;
        for (var i = 0; i < width; i++)
        {
            var current = source[i];
            var left = source[i == 0 ? 0 : i - 1];
            var right = source[i + 1 >= width ? width - 1 : i + 1];
            destination[2 * i] = (byte)((3 * current + left + 2) >> 2);
            destination[2 * i + 1] = (byte)((3 * current + right + 2) >> 2);
        }
    }

    /// <summary>取每个 ushort 的低字节到低 8 字节位，其余置零（结果值 ≤255，低字节即原值）。</summary>
    private static readonly Vector128<byte> PickLowBytes = Vector128.Create<byte>(
        (ReadOnlySpan<byte>)[0, 2, 4, 6, 8, 10, 12, 14, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80]);

    /// <summary>同 PickLowBytes，但落到高 8 字节位，便于与另一组的低 8 字节合并。</summary>
    private static readonly Vector128<byte> PickLowBytesHigh = Vector128.Create<byte>(
        (ReadOnlySpan<byte>)[0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0, 2, 4, 6, 8, 10, 12, 14]);

    /// <summary>[e0..e7, o0..o7] → [e0,o0,e1,o1,…]。</summary>
    private static readonly Vector128<byte> InterleaveEvenOdd = Vector128.Create<byte>(
        (ReadOnlySpan<byte>)[0, 8, 1, 9, 2, 10, 3, 11, 4, 12, 5, 13, 6, 14, 7, 15]);

    /// <summary>8 个字节零扩展为 8 个 ushort：字节落到各 lane 的低位（小端即原值）。</summary>
    private static readonly Vector128<byte> ByteToUshort = Vector128.Create<byte>(
        (ReadOnlySpan<byte>)[0, 0x80, 1, 0x80, 2, 0x80, 3, 0x80, 4, 0x80, 5, 0x80, 6, 0x80, 7, 0x80]);

    /// <summary>4 个字节零扩展为 4 个 int32。</summary>
    private static readonly Vector128<byte> ByteToInt = Vector128.Create<byte>(
        (ReadOnlySpan<byte>)[0, 0x80, 0x80, 0x80, 1, 0x80, 0x80, 0x80, 2, 0x80, 0x80, 0x80, 3, 0x80, 0x80, 0x80]);

    /// <summary>
    /// 水平 2 倍三角滤波（Vector256，16 像素一批）。ushort 域 16 lane 计算，出口一次饱和窄化
    /// 取低字节，再按 128 位 lane 做两次字节交错落盘。窄化与交错都在 256 位域完成，
    /// 无需跨 lane shuffle 修正——Narrow 的输出恰好是 [e0..e15 | o0..o15]，正是两条 unpack 的输入。
    /// </summary>
    public static void Horizontal2Vector256(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        var width = source.Length;
        destination[0] = source[0];
        destination[1] = (byte)((3 * source[0] + source[1 >= width ? width - 1 : 1] + 2) >> 2);
        ref var srcRef = ref MemoryMarshal.GetReference(source);
        ref var dstRef = ref MemoryMarshal.GetReference(destination);
        var three = Vector256.Create((ushort)3);
        var two = Vector256.Create((ushort)2);
        var i = 1;

        for (; i + 17 <= width; i += 16)
        {
            var current = Load16Wide(ref srcRef, i);
            var left = Load16Wide(ref srcRef, i - 1);
            var right = Load16Wide(ref srcRef, i + 1);
            var even = Vector256.ShiftRightLogical(
                Vector256.Add(Vector256.Add(Vector256.Multiply(current, three), left), two), 2);
            var odd = Vector256.ShiftRightLogical(
                Vector256.Add(Vector256.Add(Vector256.Multiply(current, three), right), two), 2);
            var packed = Vector256.Narrow(even, odd);
            var evenBytes = packed.GetLower();
            var oddBytes = packed.GetUpper();
            Vector128.StoreUnsafe(Sse2.UnpackLow(evenBytes, oddBytes), ref dstRef, (nuint)(i * 2));
            Vector128.StoreUnsafe(Sse2.UnpackHigh(evenBytes, oddBytes), ref dstRef, (nuint)(i * 2 + 16));
        }

        for (; i < width; i++)
        {
            var current = source[i];
            var left = source[i == 0 ? 0 : i - 1];
            var right = source[i + 1 >= width ? width - 1 : i + 1];
            destination[2 * i] = (byte)((3 * current + left + 2) >> 2);
            destination[2 * i + 1] = (byte)((3 * current + right + 2) >> 2);
        }
    }

    /// <summary>水平 2 倍三角滤波（Vector128，8 像素一批）。</summary>
    public static void Horizontal2Vector128(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        var width = source.Length;
        destination[0] = source[0];
        destination[1] = (byte)((3 * source[0] + source[1 >= width ? width - 1 : 1] + 2) >> 2);
        ref var srcRef = ref MemoryMarshal.GetReference(source);
        ref var dstRef = ref MemoryMarshal.GetReference(destination);
        var three = Vector128.Create((ushort)3);
        var two = Vector128.Create((ushort)2);
        var i = 1;

        for (; i + 9 <= width; i += 8)
        {
            var current = Load8Wide(ref srcRef, i);
            var left = Load8Wide(ref srcRef, i - 1);
            var right = Load8Wide(ref srcRef, i + 1);
            var even = Vector128.ShiftRightLogical(Vector128.Add(Vector128.Add(Vector128.Multiply(current, three), left), two), 2);
            var odd = Vector128.ShiftRightLogical(Vector128.Add(Vector128.Add(Vector128.Multiply(current, three), right), two), 2);
            // 两列各取 ushort 低字节（分子 ≤1022，右移后 ≤255），拼成 [e0..e7, o0..o7] 后一次 shuffle 交错落盘
            var packed = Vector128.BitwiseOr(
                Vector128.Shuffle(even.AsByte(), PickLowBytes),
                Vector128.Shuffle(odd.AsByte(), PickLowBytesHigh));
            Vector128.StoreUnsafe(Vector128.Shuffle(packed, InterleaveEvenOdd), ref dstRef, (nuint)(i * 2));
        }

        for (; i < width; i++)
        {
            var current = source[i];
            var left = source[i == 0 ? 0 : i - 1];
            var right = source[i + 1 >= width ? width - 1 : i + 1];
            destination[2 * i] = (byte)((3 * current + left + 2) >> 2);
            destination[2 * i + 1] = (byte)((3 * current + right + 2) >> 2);
        }
    }

    /// <summary>从偏移处取 16 个字节并零扩展为 16 个 ushort lane（AVX2 一条 vpmovzxbw）。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<ushort> Load16Wide(ref byte source, int offset)
    {
        var raw = Unsafe.ReadUnaligned<Vector128<byte>>(ref Unsafe.Add(ref source, offset));
        return Avx2.ConvertToVector256Int16(raw).AsUInt16();
    }

    /// <summary>从偏移处取 8 个字节并零扩展为 8 个 ushort lane。</summary>
    private static Vector128<ushort> Load8Wide(ref byte source, int offset)
    {
        var raw = Vector128.Create(Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref source, offset))).AsByte();
        return Vector128.Shuffle(raw, ByteToUshort).AsUInt16();
    }

    /// <summary>
    /// 垂直 2 倍三角滤波的一行：偶数输出行取 (3·current + above + 2) >> 2，
    /// 奇数输出行取 (3·current + below + 2) >> 2。
    /// </summary>
    public static void VerticalRowScalar(ReadOnlySpan<byte> above, ReadOnlySpan<byte> current, ReadOnlySpan<byte> below, bool evenRow, Span<byte> destination)
    {
        var neighbour = evenRow ? above : below;
        for (var i = 0; i < current.Length; i++)
        {
            destination[i] = (byte)((3 * current[i] + neighbour[i] + 2) >> 2);
        }
    }

    /// <summary>垂直 2 倍一行（Vector256，16 字节一批：两次 vpmovzxbw 装载 + 一次饱和窄化 + 一次 128 位存）。</summary>
    public static void VerticalRowVector256(ReadOnlySpan<byte> above, ReadOnlySpan<byte> current, ReadOnlySpan<byte> below, bool evenRow, Span<byte> destination)
    {
        var neighbour = evenRow ? above : below;
        var length = current.Length;
        ref var curRef = ref MemoryMarshal.GetReference(current);
        ref var nbRef = ref MemoryMarshal.GetReference(neighbour);
        ref var dstRef = ref MemoryMarshal.GetReference(destination);
        var three = Vector256.Create((ushort)3);
        var two = Vector256.Create((ushort)2);
        var i = 0;

        for (; i + 16 <= length; i += 16)
        {
            var cur = Load16Wide(ref curRef, i);
            var nb = Load16Wide(ref nbRef, i);
            var value = Vector256.ShiftRightLogical(
                Vector256.Add(Vector256.Add(Vector256.Multiply(cur, three), nb), two), 2);
            // Narrow 的第二个入参只用于填高 128 位，取 GetLower 即 16 个有效字节
            Vector128.StoreUnsafe(Vector256.Narrow(value, value).GetLower(), ref dstRef, (nuint)i);
        }

        for (; i < length; i++)
        {
            destination[i] = (byte)((3 * current[i] + neighbour[i] + 2) >> 2);
        }
    }

    /// <summary>垂直 2 倍一行（8 字节一批）。</summary>
    public static void VerticalRowVector128(ReadOnlySpan<byte> above, ReadOnlySpan<byte> current, ReadOnlySpan<byte> below, bool evenRow, Span<byte> destination)
    {
        var neighbour = evenRow ? above : below;
        var length = current.Length;
        ref var curRef = ref MemoryMarshal.GetReference(current);
        ref var nbRef = ref MemoryMarshal.GetReference(neighbour);
        ref var dstRef = ref MemoryMarshal.GetReference(destination);
        var three = Vector128.Create((ushort)3);
        var two = Vector128.Create((ushort)2);
        var i = 0;

        for (; i + 8 <= length; i += 8)
        {
            var value = Vector128.ShiftRightLogical(
                Vector128.Add(Vector128.Add(Vector128.Multiply(Load8Wide(ref curRef, i), three), Load8Wide(ref nbRef, i)), two), 2);
            Vector64.StoreUnsafe(Vector128.Shuffle(value.AsByte(), PickLowBytes).GetLower(), ref dstRef, (nuint)i);
        }

        for (; i < length; i++)
        {
            destination[i] = (byte)((3 * current[i] + neighbour[i] + 2) >> 2);
        }
    }
}
