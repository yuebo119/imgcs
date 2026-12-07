// VP8 逆变换：WHT、4×4 IDCT（向量与标量两档）与预测平均辅助。
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace ImgCs.Codecs.Webp.Vp8;

internal sealed partial class Vp8Decoder
{
    private static byte Avg3(byte a, byte b, byte c) => (byte)((a + 2 * b + c + 2) >> 2);

    private static byte Avg3P(ReadOnlySpan<byte> values, int index) => Avg3(values[index - 1], values[index], values[index + 1]);

    private static byte Avg2(byte a, byte b) => (byte)((a + b + 1) >> 1);

    private static byte Clamp(int value) => (byte)(value < 0 ? 0 : value > 255 ? 255 : value);

    /// <summary>4 个字节零扩展为 4 个 int32（0x80 索引置零）。</summary>
    private static readonly Vector128<byte> ByteToInt32 = Vector128.Create<byte>(
        (ReadOnlySpan<byte>)[0, 0x80, 0x80, 0x80, 1, 0x80, 0x80, 0x80, 2, 0x80, 0x80, 0x80, 3, 0x80, 0x80, 0x80]);

    /// <summary>RFC 6386 14.3：WHT 逆变换，两趟蝶形。</summary>
    internal static void InverseWht(ReadOnlySpan<int> input, Span<int> output)
    {
        // RFC 6386 14.3
        Span<int> first = stackalloc int[16];
        for (var i = 0; i < 4; i++)
        {
            var a1 = input[i] + input[12 + i];
            var b1 = input[4 + i] + input[8 + i];
            var c1 = input[4 + i] - input[8 + i];
            var d1 = input[i] - input[12 + i];
            first[i] = a1 + b1;
            first[4 + i] = c1 + d1;
            first[8 + i] = a1 - b1;
            first[12 + i] = d1 - c1;
        }

        for (var i = 0; i < 4; i++)
        {
            var baseIndex = i * 4;
            var a1 = first[baseIndex] + first[baseIndex + 3];
            var b1 = first[baseIndex + 1] + first[baseIndex + 2];
            var c1 = first[baseIndex + 1] - first[baseIndex + 2];
            var d1 = first[baseIndex] - first[baseIndex + 3];
            var a2 = a1 + b1;
            var b2 = c1 + d1;
            var c2 = a1 - b1;
            var d2 = d1 - c1;
            output[baseIndex] = (a2 + 3) >> 3;
            output[baseIndex + 1] = (b2 + 3) >> 3;
            output[baseIndex + 2] = (c2 + 3) >> 3;
            output[baseIndex + 3] = (d2 + 3) >> 3;
        }
    }

    /// <summary>
    /// 4×4 逆变换（RFC 6386 14.4）。两趟 1-D 变换都是「4 组同位置元素」的蝶形，
    /// 故把 4 行装进 4 个 Vector128 即可并行；两趟之间需一次转置把按列改为按行。
    /// </summary>
    internal static void InverseDct(ReadOnlySpan<int> input, Span<int> output)
    {
        // Transpose4x4 用 Sse2 的 punpck 指令做 4×4 转置。ARM64 上 Vector128 同样是
        // 硬件加速的（AdvSimd），只查 IsHardwareAccelerated 会让 X86 指令在 arm64
        // 上抛 PlatformNotSupportedException（2026-12-06 CI 首跑暴露）。此处按 X86
        // 能力判断，非 X86 回退标量；后续如需 arm64 性能再加 AdvSimd 转置路径。
        if (!Sse2.IsSupported)
        {
            InverseDctScalar(input, output);
            return;
        }

        var x0 = Vector128.Create(input[0], input[1], input[2], input[3]);
        var x1 = Vector128.Create(input[4], input[5], input[6], input[7]);
        var x2 = Vector128.Create(input[8], input[9], input[10], input[11]);
        var x3 = Vector128.Create(input[12], input[13], input[14], input[15]);

        // 趟 1：四行的同一列并行（输入按行装载，蝶形的四路即四行）
        DctButterfly(x0, x1, x2, x3, 0, out var f0, out var f1, out var f2, out var f3);
        Transpose4x4(ref f0, ref f1, ref f2, ref f3);

        // 趟 2：转置后同一向量是同行四个元素，带 +4 与 >>3
        DctButterfly(f0, f1, f2, f3, 3, out var g0, out var g1, out var g2, out var g3);
        Transpose4x4(ref g0, ref g1, ref g2, ref g3);

        var result = MemoryMarshal.Cast<int, Vector128<int>>(output);
        result[0] = g0;
        result[1] = g1;
        result[2] = g2;
        result[3] = g3;
    }

    /// <summary>一趟 1-D 变换的四路蝶形；输出顺序为 (a1+d1, b1+c1, b1-c1, a1-d1)。</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static void DctButterfly(
        Vector128<int> x0,
        Vector128<int> x1,
        Vector128<int> x2,
        Vector128<int> x3,
        int roundingShift,
        out Vector128<int> o0,
        out Vector128<int> o1,
        out Vector128<int> o2,
        out Vector128<int> o3)
    {
        var k35468 = Vector128.Create(35468);
        var k20091 = Vector128.Create(20091);
        var a1 = Vector128.Add(x0, x2);
        var b1 = Vector128.Subtract(x0, x2);
        var temp1 = Vector128.ShiftRightArithmetic(Vector128.Multiply(x1, k35468), 16);
        var temp2 = Vector128.Add(x3, Vector128.ShiftRightArithmetic(Vector128.Multiply(x3, k20091), 16));
        var c1 = Vector128.Subtract(temp1, temp2);
        var temp1B = Vector128.Add(x1, Vector128.ShiftRightArithmetic(Vector128.Multiply(x1, k20091), 16));
        var temp2B = Vector128.ShiftRightArithmetic(Vector128.Multiply(x3, k35468), 16);
        var d1 = Vector128.Add(temp1B, temp2B);

        o0 = Vector128.Add(a1, d1);
        o1 = Vector128.Add(b1, c1);
        o2 = Vector128.Subtract(b1, c1);
        o3 = Vector128.Subtract(a1, d1);

        if (roundingShift == 0) return;

        var rounding = Vector128.Create(1 << (roundingShift - 1));
        o0 = Vector128.ShiftRightArithmetic(Vector128.Add(o0, rounding), roundingShift);
        o1 = Vector128.ShiftRightArithmetic(Vector128.Add(o1, rounding), roundingShift);
        o2 = Vector128.ShiftRightArithmetic(Vector128.Add(o2, rounding), roundingShift);
        o3 = Vector128.ShiftRightArithmetic(Vector128.Add(o3, rounding), roundingShift);
    }

    /// <summary>4×4 int32 转置：x64 用 32/64 位粒度 unpack；ARM64 用标量构造（纯重排、无算术）。</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static void Transpose4x4(ref Vector128<int> r0, ref Vector128<int> r1, ref Vector128<int> r2, ref Vector128<int> r3)
    {
        if (!Sse2.IsSupported)
        {
            var c0 = Vector128.Create(r0.GetElement(0), r1.GetElement(0), r2.GetElement(0), r3.GetElement(0));
            var c1 = Vector128.Create(r0.GetElement(1), r1.GetElement(1), r2.GetElement(1), r3.GetElement(1));
            var c2 = Vector128.Create(r0.GetElement(2), r1.GetElement(2), r2.GetElement(2), r3.GetElement(2));
            var c3 = Vector128.Create(r0.GetElement(3), r1.GetElement(3), r2.GetElement(3), r3.GetElement(3));
            r0 = c0;
            r1 = c1;
            r2 = c2;
            r3 = c3;
            return;
        }

        var t0 = Sse2.UnpackLow(r0, r1);
        var t1 = Sse2.UnpackHigh(r0, r1);
        var t2 = Sse2.UnpackLow(r2, r3);
        var t3 = Sse2.UnpackHigh(r2, r3);
        r0 = Sse2.UnpackLow(t0.AsInt64(), t2.AsInt64()).AsInt32();
        r1 = Sse2.UnpackHigh(t0.AsInt64(), t2.AsInt64()).AsInt32();
        r2 = Sse2.UnpackLow(t1.AsInt64(), t3.AsInt64()).AsInt32();
        r3 = Sse2.UnpackHigh(t1.AsInt64(), t3.AsInt64()).AsInt32();
    }

    /// <summary>标量路径（回退与正确性基准）。</summary>
    internal static void InverseDctScalar(ReadOnlySpan<int> input, Span<int> output)
    {
        // RFC 6386 14.4：两趟 1-D 变换，第二趟带 +4 与 >>3
        Span<int> first = stackalloc int[16];
        for (var i = 0; i < 4; i++)
        {
            var a1 = input[i] + input[8 + i];
            var b1 = input[i] - input[8 + i];
            var temp1 = (input[4 + i] * 35468) >> 16;
            var temp2 = input[12 + i] + ((input[12 + i] * 20091) >> 16);
            var c1 = temp1 - temp2;
            temp1 = input[4 + i] + ((input[4 + i] * 20091) >> 16);
            temp2 = (input[12 + i] * 35468) >> 16;
            var d1 = temp1 + temp2;

            first[i] = a1 + d1;
            first[12 + i] = a1 - d1;
            first[4 + i] = b1 + c1;
            first[8 + i] = b1 - c1;
        }

        for (var i = 0; i < 4; i++)
        {
            var baseIndex = i * 4;
            var a1 = first[baseIndex] + first[baseIndex + 2];
            var b1 = first[baseIndex] - first[baseIndex + 2];
            var temp1 = (first[baseIndex + 1] * 35468) >> 16;
            var temp2 = first[baseIndex + 3] + ((first[baseIndex + 3] * 20091) >> 16);
            var c1 = temp1 - temp2;
            temp1 = first[baseIndex + 1] + ((first[baseIndex + 1] * 20091) >> 16);
            temp2 = (first[baseIndex + 3] * 35468) >> 16;
            var d1 = temp1 + temp2;
            output[baseIndex] = (a1 + d1 + 4) >> 3;
            output[baseIndex + 3] = (a1 - d1 + 4) >> 3;
            output[baseIndex + 1] = (b1 + c1 + 4) >> 3;
            output[baseIndex + 2] = (b1 - c1 + 4) >> 3;
        }
    }
}
