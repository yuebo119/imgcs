// 上采样与色彩转换（T-M1-06）。全部整数实现（ADR-005），三档 SIMD 输出逐字节一致。
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace ImgCs.Codecs.Jpeg.Kernels;

internal static class Upsample
{
    /// <summary>按运行时能力选择三档之一（ADR-002）。</summary>
    public static void Horizontal2(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        if (Vector256.IsHardwareAccelerated) Horizontal2Vector256(source, destination);
        else Horizontal2Vector128(source, destination);
    }

    /// <summary>垂直 2 倍一行，按运行时能力选档。</summary>
    public static void VerticalRow(ReadOnlySpan<byte> above, ReadOnlySpan<byte> current, ReadOnlySpan<byte> below, bool evenRow, Span<byte> destination)
    {
        if (Vector256.IsHardwareAccelerated) VerticalRowVector256(above, current, below, evenRow, destination);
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

    /// <summary>水平 2 倍三角滤波（Vector256，8 像素一批）。</summary>
    public static void Horizontal2Vector256(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        var width = source.Length;
        Span<int> evenLanes = stackalloc int[8];
        Span<int> oddLanes = stackalloc int[8];
        // i=0 的左侧邻居需要复制延拓，向量装载无法表达，先标量处理首像素。
        destination[0] = source[0];
        destination[1] = (byte)((3 * source[0] + source[1 >= width ? width - 1 : 1] + 2) >> 2);
        var i = 1;

        for (; i + 9 <= width; i += 8)
        {
            var current = Load8(source, i);
            var left = Load8(source, i == 0 ? 0 : i - 1);
            var right = Load8(source, i + 1 >= width ? width - 1 : i + 1);

            var even = Vector256.ShiftRightArithmetic(Vector256.Add(Vector256.Add(Vector256.Multiply(current, Vector256.Create(3)), left), Vector256.Create(2)), 2);
            var odd = Vector256.ShiftRightArithmetic(Vector256.Add(Vector256.Add(Vector256.Multiply(current, Vector256.Create(3)), right), Vector256.Create(2)), 2);
            even.CopyTo(evenLanes);
            odd.CopyTo(oddLanes);

            for (var lane = 0; lane < 8; lane++)
            {
                destination[(i + lane) * 2] = (byte)evenLanes[lane];
                destination[(i + lane) * 2 + 1] = (byte)oddLanes[lane];
            }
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

    /// <summary>水平 2 倍三角滤波（Vector128，4 像素一批）。</summary>
    public static void Horizontal2Vector128(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        var width = source.Length;
        Span<int> evenLanes = stackalloc int[4];
        Span<int> oddLanes = stackalloc int[4];
        destination[0] = source[0];
        destination[1] = (byte)((3 * source[0] + source[1 >= width ? width - 1 : 1] + 2) >> 2);
        var i = 1;

        for (; i + 5 <= width; i += 4)
        {
            var current = Load4(source, i);
            var left = Load4(source, i == 0 ? 0 : i - 1);
            var right = Load4(source, i + 1 >= width ? width - 1 : i + 1);

            var even = Vector128.ShiftRightArithmetic(Vector128.Add(Vector128.Add(Vector128.Multiply(current, Vector128.Create(3)), left), Vector128.Create(2)), 2);
            var odd = Vector128.ShiftRightArithmetic(Vector128.Add(Vector128.Add(Vector128.Multiply(current, Vector128.Create(3)), right), Vector128.Create(2)), 2);
            even.CopyTo(evenLanes);
            odd.CopyTo(oddLanes);

            for (var lane = 0; lane < 4; lane++)
            {
                destination[(i + lane) * 2] = (byte)evenLanes[lane];
                destination[(i + lane) * 2 + 1] = (byte)oddLanes[lane];
            }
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

    /// <summary>垂直 2 倍一行（8 像素一批）。</summary>
    public static void VerticalRowVector256(ReadOnlySpan<byte> above, ReadOnlySpan<byte> current, ReadOnlySpan<byte> below, bool evenRow, Span<byte> destination)
    {
        var neighbour = evenRow ? above : below;
        Span<int> lanes = stackalloc int[8];
        var i = 0;

        for (; i + 8 <= current.Length; i += 8)
        {
            var value = Vector256.ShiftRightArithmetic(
                Vector256.Add(Vector256.Add(Vector256.Multiply(Load8(current, i), Vector256.Create(3)), Load8(neighbour, i)), Vector256.Create(2)), 2);
            value.CopyTo(lanes);
            for (var lane = 0; lane < 8; lane++) destination[i + lane] = (byte)lanes[lane];
        }

        for (; i < current.Length; i++)
        {
            destination[i] = (byte)((3 * current[i] + neighbour[i] + 2) >> 2);
        }
    }

    /// <summary>垂直 2 倍一行（4 像素一批）。</summary>
    public static void VerticalRowVector128(ReadOnlySpan<byte> above, ReadOnlySpan<byte> current, ReadOnlySpan<byte> below, bool evenRow, Span<byte> destination)
    {
        var neighbour = evenRow ? above : below;
        Span<int> lanes = stackalloc int[4];
        var i = 0;

        for (; i + 4 <= current.Length; i += 4)
        {
            var value = Vector128.ShiftRightArithmetic(
                Vector128.Add(Vector128.Add(Vector128.Multiply(Load4(current, i), Vector128.Create(3)), Load4(neighbour, i)), Vector128.Create(2)), 2);
            value.CopyTo(lanes);
            for (var lane = 0; lane < 4; lane++) destination[i + lane] = (byte)lanes[lane];
        }

        for (; i < current.Length; i++)
        {
            destination[i] = (byte)((3 * current[i] + neighbour[i] + 2) >> 2);
        }
    }

    private static Vector256<int> Load8(ReadOnlySpan<byte> source, int offset)
    {
        var span = source.Slice(offset, 8);
        return Vector256.Create(span[0], span[1], span[2], span[3], span[4], span[5], span[6], span[7]);
    }

    private static Vector128<int> Load4(ReadOnlySpan<byte> source, int offset)
    {
        var span = source.Slice(offset, 4);
        return Vector128.Create(span[0], span[1], span[2], span[3]);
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

    /// <summary>按运行时能力选择三档之一（ADR-002）。</summary>
    public static void YCbCrToRgba(ReadOnlySpan<byte> y, ReadOnlySpan<byte> cb, ReadOnlySpan<byte> cr, Span<byte> destination, int pixelCount)
    {
        if (Vector256.IsHardwareAccelerated) YCbCrToRgbaPacked(y, cb, cr, destination, pixelCount);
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
        Span<int> rLanes = stackalloc int[8];
        Span<int> gLanes = stackalloc int[8];
        Span<int> bLanes = stackalloc int[8];
        var i = 0;

        for (; i + 8 <= pixelCount; i += 8)
        {
            var yv = Load8(y, i);
            var cbv = Vector256.Subtract(Load8(cb, i), Vector256.Create(128));
            var crv = Vector256.Subtract(Load8(cr, i), Vector256.Create(128));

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
        var interleave = Vector128.Create<byte>((ReadOnlySpan<byte>)[0, 4, 8, 12, 1, 5, 9, 13, 2, 6, 10, 14, 3, 7, 11, 15]);
        var alpha = Vector128.Create(255);
        ref var dstRef = ref MemoryMarshal.GetReference(destination);
        var i = 0;

        for (; i + 8 <= pixelCount; i += 8)
        {
            var yv = Load8(y, i);
            var cbv = Vector256.Subtract(Load8(cb, i), Vector256.Create(128));
            var crv = Vector256.Subtract(Load8(cr, i), Vector256.Create(128));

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

    /// <summary>灰度展开到 RGBA（标量）。</summary>
    public static void GrayToRgba(ReadOnlySpan<byte> y, Span<byte> destination, int pixelCount)
    {
        for (var i = 0; i < pixelCount; i++)
        {
            var value = y[i];
            var offset = i * 4;
            destination[offset] = value;
            destination[offset + 1] = value;
            destination[offset + 2] = value;
            destination[offset + 3] = 255;
        }
    }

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

    private static Vector256<int> Load8(ReadOnlySpan<byte> source, int offset)
    {
        var span = source.Slice(offset, 8);
        return Vector256.Create(span[0], span[1], span[2], span[3], span[4], span[5], span[6], span[7]);
    }

    private static Vector128<int> Load4(ReadOnlySpan<byte> source, int offset)
    {
        var span = source.Slice(offset, 4);
        return Vector128.Create(span[0], span[1], span[2], span[3]);
    }
}
