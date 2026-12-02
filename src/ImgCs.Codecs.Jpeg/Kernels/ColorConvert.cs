// JPEG 色彩转换（T-M1-06）：BT.601 全范围 YCbCr → RGBA8 与灰度展开，全部整数实现（ADR-005）。
// kernel: jpeg.colortransform
// falsified: none
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using ImgCs.Core.Simd;

namespace ImgCs.Codecs.Jpeg.Kernels;

/// <summary>YCbCr → RGBA8 与灰度展开。系数为 BT.601 全范围，16 位定点。</summary>
internal static partial class ColorConvert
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
}
