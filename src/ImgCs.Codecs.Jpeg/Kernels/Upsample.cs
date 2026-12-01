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

/// <summary>YCbCr → RGBA8 与灰度展开。系数为 BT.601 全范围，16 位定点。</summary>
internal static class ColorConvert
{
    private const int CrToR = 91881;   // 1.402 × 2^16
    private const int CbToG = 22554;   // 0.344136 × 2^16
    private const int CrToG = 46802;   // 0.714136 × 2^16
    private const int CbToB = 116130;  // 1.772 × 2^16
    private const int Half = 1 << 15;

    /// <summary>
    /// 按运行时能力选择（ADR-002）。优先 Q7 的 16 像素批量版（Vector256&lt;short&gt; 16 lane），
    /// 依次回退 Q7 的 8 像素版、Q16 打包版、Vector128 标量中转版。
    /// 段级相对 Q16 的 Vector256&lt;int&gt; 约 3.4×，16 lane 再比 8 lane 快 1.4–1.5×（--kernel jpeg-color-q7 三次复现，
    /// 两版逐像素一致）。
    /// </summary>
    public static void YCbCrToRgba(ReadOnlySpan<byte> y, ReadOnlySpan<byte> cb, ReadOnlySpan<byte> cr, Span<byte> destination, int pixelCount)
    {
        if (SimdCaps.Avx2) YCbCrToRgbaQ7Vector256(y, cb, cr, destination, pixelCount);
        else if (SimdCaps.Sse41) YCbCrToRgbaQ7(y, cb, cr, destination, pixelCount);
        else if (SimdCaps.Vector256Accelerated) YCbCrToRgbaPacked(y, cb, cr, destination, pixelCount);
        else YCbCrToRgbaVector128(y, cb, cr, destination, pixelCount);
    }

    /// <summary>三通道转 RGBA（标量）。</summary>
    public static void YCbCrToRgbaScalar(ReadOnlySpan<byte> y, ReadOnlySpan<byte> cb, ReadOnlySpan<byte> cr, Span<byte> destination, int pixelCount)
    {
        for (var i = 0; i < pixelCount; i++)
        {
            var luma = y[i];
            var blue = cb[i] - 128;
            var red = cr[i] - 128;

            var r = luma + RoundShift16(CrToR * red);
            var g = luma - RoundShift16(CbToG * blue + CrToG * red);
            var b = luma + RoundShift16(CbToB * blue);

            var offset = i * 4;
            destination[offset] = Clamp(r);
            destination[offset + 1] = Clamp(g);
            destination[offset + 2] = Clamp(b);
            destination[offset + 3] = 255;
        }
    }

    /// <summary>三通道转 RGBA（Vector256，8 像素一批）。</summary>
    public static void YCbCrToRgbaVector256(ReadOnlySpan<byte> y, ReadOnlySpan<byte> cb, ReadOnlySpan<byte> cr, Span<byte> destination, int pixelCount)
    {
        var useFastLoad = FastLoadEnabled && SimdCaps.Avx2;
        Span<int> rLanes = stackalloc int[8];
        Span<int> gLanes = stackalloc int[8];
        Span<int> bLanes = stackalloc int[8];
        var i = 0;

        for (; i + 8 <= pixelCount; i += 8)
        {
            var yv = Load8(y, i, useFastLoad);
            var cbv = Vector256.Subtract(Load8(cb, i, useFastLoad), Vector256.Create(128));
            var crv = Vector256.Subtract(Load8(cr, i, useFastLoad), Vector256.Create(128));

            var r = Vector256.Add(yv, RoundShift16Vector(Vector256.Multiply(crv, Vector256.Create(CrToR))));
            var gDelta = Vector256.Add(
                Vector256.Multiply(cbv, Vector256.Create(CbToG)),
                Vector256.Multiply(crv, Vector256.Create(CrToG)));
            var g = Vector256.Subtract(yv, RoundShift16Vector(gDelta));
            var b = Vector256.Add(yv, RoundShift16Vector(Vector256.Multiply(cbv, Vector256.Create(CbToB))));

            ClampVector(r).CopyTo(rLanes);
            ClampVector(g).CopyTo(gLanes);
            ClampVector(b).CopyTo(bLanes);

            for (var lane = 0; lane < 8; lane++)
            {
                var offset = (i + lane) * 4;
                destination[offset] = (byte)rLanes[lane];
                destination[offset + 1] = (byte)gLanes[lane];
                destination[offset + 2] = (byte)bLanes[lane];
                destination[offset + 3] = 255;
            }
        }

        for (; i < pixelCount; i++)
        {
            YCbCrToRgbaScalar(y.Slice(i, 1), cb.Slice(i, 1), cr.Slice(i, 1), destination.Slice(i * 4), 1);
        }
    }

    /// <summary>三通道转 RGBA（Vector256 计算 + 两级饱和打包，8 像素一批）。
    /// 饱和打包与逐通道 clamp 等价（int 到 short 再到 byte），省掉栈中转与逐字节写。</summary>
    public static void YCbCrToRgbaPacked(ReadOnlySpan<byte> y, ReadOnlySpan<byte> cb, ReadOnlySpan<byte> cr, Span<byte> destination, int pixelCount)
    {
        var useFastLoad = FastLoadEnabled && SimdCaps.Avx2;
        var interleave = Vector128.Create<byte>((ReadOnlySpan<byte>)[0, 4, 8, 12, 1, 5, 9, 13, 2, 6, 10, 14, 3, 7, 11, 15]);
        var alpha = Vector128.Create(255);
        ref var dstRef = ref MemoryMarshal.GetReference(destination);
        var i = 0;

        for (; i + 8 <= pixelCount; i += 8)
        {
            var yv = Load8(y, i, useFastLoad);
            var cbv = Vector256.Subtract(Load8(cb, i, useFastLoad), Vector256.Create(128));
            var crv = Vector256.Subtract(Load8(cr, i, useFastLoad), Vector256.Create(128));

            var r = Vector256.Add(yv, RoundShift16Vector(Vector256.Multiply(crv, Vector256.Create(CrToR))));
            var gDelta = Vector256.Add(
                Vector256.Multiply(cbv, Vector256.Create(CbToG)),
                Vector256.Multiply(crv, Vector256.Create(CrToG)));
            var g = Vector256.Subtract(yv, RoundShift16Vector(gDelta));
            var b = Vector256.Add(yv, RoundShift16Vector(Vector256.Multiply(cbv, Vector256.Create(CbToB))));

            Vector128.StoreUnsafe(PackRgba(ClampVector128(r.GetLower()), ClampVector128(g.GetLower()), ClampVector128(b.GetLower()), interleave, alpha), ref dstRef, (nuint)(i * 4));
            Vector128.StoreUnsafe(PackRgba(ClampVector128(r.GetUpper()), ClampVector128(g.GetUpper()), ClampVector128(b.GetUpper()), interleave, alpha), ref dstRef, (nuint)(i * 4 + 16));
        }

        for (; i < pixelCount; i++)
        {
            YCbCrToRgbaScalar(y.Slice(i, 1), cb.Slice(i, 1), cr.Slice(i, 1), destination.Slice(i * 4), 1);
        }
    }

    private static Vector128<byte> PackRgba(Vector128<int> r, Vector128<int> g, Vector128<int> b, Vector128<byte> interleave, Vector128<int> alpha)
    {
        var rg = Vector128.Narrow(r, g);
        var ba = Vector128.Narrow(b, alpha);
        return Vector128.Shuffle(Vector128.Narrow(rg.AsUInt16(), ba.AsUInt16()), interleave);
    }

    /// <summary>
    /// Q7 定点版（沙盒候选，未接入生产）：系数放大 128 倍（CrToR=179、CbToG=44、CrToG=91、CbToB=227），
    /// 乘积与 delta 全程 fit int16（最大 227×128=29056），用 Vector128&lt;short&gt; 8 lane。
    /// 相比 Q16 版的 Vector256&lt;int&gt;：pmullw（5 周期）替代 pmulld（10 周期）、寄存器与带宽减半、
    /// 饱和打包用两条 punpck 取代两级 narrow。代价是精度降约 0.5 LSB、产物必变。
    /// </summary>
    public static void YCbCrToRgbaQ7(ReadOnlySpan<byte> y, ReadOnlySpan<byte> cb, ReadOnlySpan<byte> cr, Span<byte> destination, int pixelCount)
    {
        var cr7 = Vector128.Create((short)179);
        var cbg7 = Vector128.Create((short)44);
        var crg7 = Vector128.Create((short)91);
        var cb7 = Vector128.Create((short)227);
        var half = Vector128.Create((short)64);
        var bias = Vector128.Create((short)128);
        var alpha = Vector128.Create((short)255);
        ref var dstRef = ref MemoryMarshal.GetReference(destination);
        var i = 0;

        for (; i + 8 <= pixelCount; i += 8)
        {
            var yv = Load8Short(y, i);
            var cbv = Vector128.Subtract(Load8Short(cb, i), bias);
            var crv = Vector128.Subtract(Load8Short(cr, i), bias);

            var dr = Vector128.ShiftRightArithmetic(Vector128.Add(Vector128.Multiply(crv, cr7), half), 7);
            var dg = Vector128.ShiftRightArithmetic(
                Vector128.Add(Vector128.Add(Vector128.Multiply(cbv, cbg7), Vector128.Multiply(crv, crg7)), half), 7);
            var db = Vector128.ShiftRightArithmetic(Vector128.Add(Vector128.Multiply(cbv, cb7), half), 7);

            var r = ClampShort(Vector128.Add(yv, dr));
            var g = ClampShort(Vector128.Subtract(yv, dg));
            var b = ClampShort(Vector128.Add(yv, db));

            var rgbLo = Sse2.PackUnsignedSaturate(r, g);     // [r0..r7, g0..g7]
            var rgbHi = Sse2.PackUnsignedSaturate(b, alpha); // [b0..b7, 255..]
            var ab = Sse2.UnpackLow(rgbLo, rgbHi);           // [r0,b0,r1,b1,...]
            var gh = Sse2.UnpackHigh(rgbLo, rgbHi);          // [g0,a0,g1,a1,...]
            Vector128.StoreUnsafe(Sse2.UnpackLow(ab, gh), ref dstRef, (nuint)(i * 4));
            Vector128.StoreUnsafe(Sse2.UnpackHigh(ab, gh), ref dstRef, (nuint)(i * 4 + 16));
        }

        for (; i < pixelCount; i++)
        {
            var luma = y[i];
            var blue = cb[i] - 128;
            var red = cr[i] - 128;
            var r = luma + ((179 * red + 64) >> 7);
            var g = luma - ((44 * blue + 91 * red + 64) >> 7);
            var b = luma + ((227 * blue + 64) >> 7);
            var offset = i * 4;
            destination[offset] = Clamp(r);
            destination[offset + 1] = Clamp(g);
            destination[offset + 2] = Clamp(b);
            destination[offset + 3] = 255;
        }
    }

    /// <summary>
    /// Q7 定点版 16 像素批量（Vector256&lt;short&gt; 16 lane，生产默认）：与 8 像素版逐像素一致
    /// （同一 Q7 系数与舍入，--kernel jpeg-color-q7 对拍差异 0），每条指令处理两倍数据。
    /// 布局：r/g/b 各 16 lane 经 Narrow 成 [r0..r15|g0..g15]，低 128 位 r、高 128 位 g。
    /// </summary>
    public static void YCbCrToRgbaQ7Vector256(ReadOnlySpan<byte> y, ReadOnlySpan<byte> cb, ReadOnlySpan<byte> cr, Span<byte> destination, int pixelCount)
    {
        var cr7 = Vector256.Create((short)179);
        var cbg7 = Vector256.Create((short)44);
        var crg7 = Vector256.Create((short)91);
        var cb7 = Vector256.Create((short)227);
        var half = Vector256.Create((short)64);
        var bias = Vector256.Create((short)128);
        var alpha = Vector256.Create((short)255);
        ref var dstRef = ref MemoryMarshal.GetReference(destination);
        var i = 0;

        for (; i + 16 <= pixelCount; i += 16)
        {
            var yv = Load16Short(y, i);
            var cbv = Vector256.Subtract(Load16Short(cb, i), bias);
            var crv = Vector256.Subtract(Load16Short(cr, i), bias);

            var dr = Vector256.ShiftRightArithmetic(Vector256.Add(Vector256.Multiply(crv, cr7), half), 7);
            var dg = Vector256.ShiftRightArithmetic(
                Vector256.Add(Vector256.Add(Vector256.Multiply(cbv, cbg7), Vector256.Multiply(crv, crg7)), half), 7);
            var db = Vector256.ShiftRightArithmetic(Vector256.Add(Vector256.Multiply(cbv, cb7), half), 7);

            var r = ClampShort256(Vector256.Add(yv, dr));
            var g = ClampShort256(Vector256.Subtract(yv, dg));
            var b = ClampShort256(Vector256.Add(yv, db));

            // 走 ushort 重载：Narrow(short,short) 会饱和到 sbyte（200 被压成 127），
            // 而 r/g/b 已 clamp 到 0..255，用 ushort 饱和到 byte 才是正确语义。
            // 布局：[r0..r15 | g0..g15] 与 [b0..b15 | a0..a15]，低 128 位是 r/b，高 128 位是 g/a。
            Vector256<byte> rg = Vector256.Narrow(r.AsUInt16(), g.AsUInt16());
            Vector256<byte> ba = Vector256.Narrow(b.AsUInt16(), alpha.AsUInt16());

            // 像素 0-7：r/b 取 Lower 低半，g/a 取 Upper 低半
            Vector128<byte> ab0 = Sse2.UnpackLow(rg.GetLower(), ba.GetLower());
            Vector128<byte> gh0 = Sse2.UnpackLow(rg.GetUpper(), ba.GetUpper());
            Vector128.StoreUnsafe(Sse2.UnpackLow(ab0, gh0), ref dstRef, (nuint)(i * 4));
            Vector128.StoreUnsafe(Sse2.UnpackHigh(ab0, gh0), ref dstRef, (nuint)(i * 4 + 16));

            // 像素 8-15：r/b 取 Lower 高半，g/a 取 Upper 高半
            Vector128<byte> ab1 = Sse2.UnpackHigh(rg.GetLower(), ba.GetLower());
            Vector128<byte> gh1 = Sse2.UnpackHigh(rg.GetUpper(), ba.GetUpper());
            Vector128.StoreUnsafe(Sse2.UnpackLow(ab1, gh1), ref dstRef, (nuint)(i * 4 + 32));
            Vector128.StoreUnsafe(Sse2.UnpackHigh(ab1, gh1), ref dstRef, (nuint)(i * 4 + 48));
        }

        for (; i < pixelCount; i++)
        {
            var luma = y[i];
            var blue = cb[i] - 128;
            var red = cr[i] - 128;
            var r = luma + ((179 * red + 64) >> 7);
            var g = luma - ((44 * blue + 91 * red + 64) >> 7);
            var b = luma + ((227 * blue + 64) >> 7);
            var offset = i * 4;
            destination[offset] = Clamp(r);
            destination[offset + 1] = Clamp(g);
            destination[offset + 2] = Clamp(b);
            destination[offset + 3] = 255;
        }
    }

    private static Vector256<short> Load16Short(ReadOnlySpan<byte> source, int offset)
    {
        ref var srcRef = ref MemoryMarshal.GetReference(source);
        return Avx2.ConvertToVector256Int16(Vector128.LoadUnsafe(ref srcRef, (nuint)offset));
    }

    private static Vector256<short> ClampShort256(Vector256<short> value) =>
        Vector256.Min(Vector256.Max(value, Vector256<short>.Zero), Vector256.Create((short)255));

    private static Vector128<short> Load8Short(ReadOnlySpan<byte> source, int offset)
    {
        ref var srcRef = ref MemoryMarshal.GetReference(source);
        var raw = Vector128.Create(Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref srcRef, offset))).AsByte();
        return Sse41.ConvertToVector128Int16(raw);
    }

    private static Vector128<short> ClampShort(Vector128<short> value) =>
        Vector128.Min(Vector128.Max(value, Vector128<short>.Zero), Vector128.Create((short)255));

    /// <summary>三通道转 RGBA（Vector128，4 像素一批）。</summary>
    public static void YCbCrToRgbaVector128(ReadOnlySpan<byte> y, ReadOnlySpan<byte> cb, ReadOnlySpan<byte> cr, Span<byte> destination, int pixelCount)
    {
        Span<int> rLanes = stackalloc int[4];
        Span<int> gLanes = stackalloc int[4];
        Span<int> bLanes = stackalloc int[4];
        var i = 0;

        for (; i + 4 <= pixelCount; i += 4)
        {
            var yv = Load4(y, i);
            var cbv = Vector128.Subtract(Load4(cb, i), Vector128.Create(128));
            var crv = Vector128.Subtract(Load4(cr, i), Vector128.Create(128));

            var r = Vector128.Add(yv, RoundShift16Vector128(Vector128.Multiply(crv, Vector128.Create(CrToR))));
            var gDelta = Vector128.Add(
                Vector128.Multiply(cbv, Vector128.Create(CbToG)),
                Vector128.Multiply(crv, Vector128.Create(CrToG)));
            var g = Vector128.Subtract(yv, RoundShift16Vector128(gDelta));
            var b = Vector128.Add(yv, RoundShift16Vector128(Vector128.Multiply(cbv, Vector128.Create(CbToB))));

            ClampVector128(r).CopyTo(rLanes);
            ClampVector128(g).CopyTo(gLanes);
            ClampVector128(b).CopyTo(bLanes);

            for (var lane = 0; lane < 4; lane++)
            {
                var offset = (i + lane) * 4;
                destination[offset] = (byte)rLanes[lane];
                destination[offset + 1] = (byte)gLanes[lane];
                destination[offset + 2] = (byte)bLanes[lane];
                destination[offset + 3] = 255;
            }
        }

        for (; i < pixelCount; i++)
        {
            YCbCrToRgbaScalar(y.Slice(i, 1), cb.Slice(i, 1), cr.Slice(i, 1), destination.Slice(i * 4), 1);
        }
    }

    /// <summary>灰度展开到 RGBA：8 像素一批，两次字节 shuffle 展开成 32 字节，标量尾部兜底。</summary>
    public static void GrayToRgba(ReadOnlySpan<byte> y, Span<byte> destination, int pixelCount)
    {
        var i = 0;
        if (SimdCaps.Vector128Accelerated)
        {
            ref var srcRef = ref MemoryMarshal.GetReference(y);
            ref var dstRef = ref MemoryMarshal.GetReference(destination);
            for (; i + 8 <= pixelCount; i += 8)
            {
                var raw = Vector128.Create(Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref srcRef, i))).AsByte();
                Vector128.StoreUnsafe(
                    Vector128.BitwiseOr(Vector128.Shuffle(raw, GrayLowPattern), GrayAlpha), ref dstRef, (nuint)(i * 4));
                Vector128.StoreUnsafe(
                    Vector128.BitwiseOr(Vector128.Shuffle(raw, GrayHighPattern), GrayAlpha), ref dstRef, (nuint)(i * 4 + 16));
            }
        }

        for (; i < pixelCount; i++)
        {
            var value = y[i];
            var offset = i * 4;
            destination[offset] = value;
            destination[offset + 1] = value;
            destination[offset + 2] = value;
            destination[offset + 3] = 255;
        }
    }

    /// <summary>灰度展开前 4 个像素的字节索引（第 4 字节交给 <see cref="GrayAlpha"/> 填 255）。</summary>
    private static readonly Vector128<byte> GrayLowPattern = Vector128.Create<byte>(
        (ReadOnlySpan<byte>)[0, 0, 0, 0x80, 1, 1, 1, 0x80, 2, 2, 2, 0x80, 3, 3, 3, 0x80]);

    /// <summary>灰度展开后 4 个像素的字节索引。</summary>
    private static readonly Vector128<byte> GrayHighPattern = Vector128.Create<byte>(
        (ReadOnlySpan<byte>)[4, 4, 4, 0x80, 5, 5, 5, 0x80, 6, 6, 6, 0x80, 7, 7, 7, 0x80]);

    /// <summary>每个像素第 4 字节写 255 的掩码。</summary>
    private static readonly Vector128<byte> GrayAlpha = Vector128.Create<byte>(
        (ReadOnlySpan<byte>)[0, 0, 0, 255, 0, 0, 0, 255, 0, 0, 0, 255, 0, 0, 0, 255]);

    private static byte Clamp(int value) => (byte)(value < 0 ? 0 : value > 255 ? 255 : value);

    /// <summary>对称舍入右移 16 位：按绝对值加半后右移，再还原符号。</summary>
    private static int RoundShift16(int value) => value >= 0 ? (value + Half) >> 16 : -((-value + Half) >> 16);

    private static Vector256<int> RoundShift16Vector(Vector256<int> value)
    {
        var sign = Vector256.ShiftRightArithmetic(value, 31);
        var magnitude = Vector256.Subtract(Vector256.Xor(value, sign), sign);
        var rounded = Vector256.ShiftRightLogical(Vector256.Add(magnitude, Vector256.Create(Half)), 16);
        return Vector256.Subtract(Vector256.Xor(rounded, sign), sign);
    }

    private static Vector128<int> RoundShift16Vector128(Vector128<int> value)
    {
        var sign = Vector128.ShiftRightArithmetic(value, 31);
        var magnitude = Vector128.Subtract(Vector128.Xor(value, sign), sign);
        var rounded = Vector128.ShiftRightLogical(Vector128.Add(magnitude, Vector128.Create(Half)), 16);
        return Vector128.Subtract(Vector128.Xor(rounded, sign), sign);
    }

    private static Vector256<int> ClampVector(Vector256<int> value) =>
        Vector256.Min(Vector256.Max(value, Vector256<int>.Zero), Vector256.Create(255));

    private static Vector128<int> ClampVector128(Vector128<int> value) =>
        Vector128.Min(Vector128.Max(value, Vector128<int>.Zero), Vector128.Create(255));

    /// <summary>4 个字节零扩展为 4 个 int32（字节落各 lane 低位，小端即原值）。</summary>
    private static readonly Vector128<byte> ByteToInt = Vector128.Create<byte>(
        (ReadOnlySpan<byte>)[0, 0x80, 0x80, 0x80, 1, 0x80, 0x80, 0x80, 2, 0x80, 0x80, 0x80, 3, 0x80, 0x80, 0x80]);

    /// <summary>装载 8 个字节并零扩展为 8 个 int lane。AVX2 下用单条 vpmovzxbd。</summary>
    private static Vector256<int> Load8(ReadOnlySpan<byte> source, int offset, bool useFastLoad)
    {
        if (useFastLoad)
        {
            ref var srcRef = ref MemoryMarshal.GetReference(source);
            var half = Vector64.Create(Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref srcRef, offset))).AsByte();
            return Avx2.ConvertToVector256Int32(half.ToVector128());
        }

        return Vector256.Create(Load4(source, offset), Load4(source, offset + 4));
    }

    /// <summary>诊断开关：两态对比用（--kernel jpeg-color-load）。默认走 vpmovzxbd。</summary>
    internal static bool FastLoadEnabled = true;

    private static Vector128<int> Load4(ReadOnlySpan<byte> source, int offset)
    {
        ref var srcRef = ref MemoryMarshal.GetReference(source);
        var raw = Vector128.Create(Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref srcRef, offset))).AsByte();
        return Vector128.Shuffle(raw, ByteToInt).AsInt32();
    }
}
