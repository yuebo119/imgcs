// JPEG 色彩转换的装载、舍入与回退路径：Vector128 版、灰度展开、共享辅助。
// kernel: jpeg.colortransform.load
// falsified: none
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using ImgCs.Core.Simd;

namespace ImgCs.Codecs.Jpeg.Kernels;

internal static partial class ColorConvert
{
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
