// 色度采样（RGBA → 8×8 的 Cb/Cr 块，2×2 降采样后逐采样转换再取平均）。
// 与 JpegEncoder.EncodeChromaBlock 的 2×2 路径同构：先对每个采样做整数 BT.601 转换（含舍入），
// 再累加四个采样、整除 4、减 128。这个顺序是产物逐字节一致的前提，不能改成先平均后转换。
// kernel: jpeg.sample.chroma
// falsified: BL-31
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace ImgCs.Codecs.Jpeg.Kernels;

internal static class ChromaSample
{
    private const int Round = 8421376;

    /// <summary>8×8 色度块标量采样（2×2 降采样）。</summary>
    public static void SampleBlock(ReadOnlySpan<byte> rgba, int sourceStride, Span<int> block, bool isCr)
    {
        for (var y = 0; y < 8; y++)
        {
            var target = y * 8;
            for (var x = 0; x < 8; x++)
            {
                var accum = 0;
                for (var dy = 0; dy < 2; dy++)
                {
                    var row = (y * 2 + dy) * sourceStride + x * 2 * 4;
                    for (var dx = 0; dx < 2; dx++)
                    {
                        var offset = row + dx * 4;
                        accum += ConvertOne(rgba[offset], rgba[offset + 1], rgba[offset + 2], isCr);
                    }
                }

                block[target + x] = accum / 4 - 128;
            }
        }
    }

    /// <summary>8×8 色度块 Vector128 采样（2×2 降采样）：每行 8 个源像素配对求和后两行合并。</summary>
    public static void SampleBlockVector128(ReadOnlySpan<byte> rgba, int sourceStride, Span<int> block, bool isCr)
    {
        var redIndex = Vector128.Create<byte>((ReadOnlySpan<byte>)[0, 4, 8, 12, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80]);
        var greenIndex = Vector128.Create<byte>((ReadOnlySpan<byte>)[1, 5, 9, 13, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80]);
        var blueIndex = Vector128.Create<byte>((ReadOnlySpan<byte>)[2, 6, 10, 14, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80]);
        var wr = Vector128.Create(isCr ? 32768 : -11056);
        var wg = Vector128.Create(isCr ? -27440 : -21712);
        var wb = Vector128.Create(isCr ? -5328 : 32768);
        var round = Vector128.Create(Round);
        var bias = Vector128.Create(-128);
        ref var blockRef = ref MemoryMarshal.GetReference(block);

        for (var y = 0; y < 8; y++)
        {
            ref var row0 = ref MemoryMarshal.GetReference(rgba.Slice(y * 2 * sourceStride));
            ref var row1 = ref MemoryMarshal.GetReference(rgba.Slice((y * 2 + 1) * sourceStride));
            for (var half = 0; half < 2; half++)
            {
                var offset = half * 32;
                var pair0 = PairSums(
                    Convert4(ref row0, offset, redIndex, greenIndex, blueIndex, wr, wg, wb, round),
                    Convert4(ref row0, offset + 16, redIndex, greenIndex, blueIndex, wr, wg, wb, round));
                var pair1 = PairSums(
                    Convert4(ref row1, offset, redIndex, greenIndex, blueIndex, wr, wg, wb, round),
                    Convert4(ref row1, offset + 16, redIndex, greenIndex, blueIndex, wr, wg, wb, round));
                var total = Vector128.Add(pair0, pair1);
                var scaled = DivideBy4(total);
                Vector128.StoreUnsafe(Vector128.Add(scaled, bias), ref blockRef, (nuint)(y * 8 + half * 4));
            }
        }
    }

    /// <summary>8×8 色度块标量采样（1×1，用于 4:4:4 的对照与回退）。</summary>
    public static void SampleBlock444(ReadOnlySpan<byte> rgba, int sourceStride, Span<int> block, bool isCr)
    {
        for (var y = 0; y < 8; y++)
        {
            var row = y * sourceStride;
            var target = y * 8;
            for (var x = 0; x < 8; x++)
            {
                var offset = row + (x * 4);
                block[target + x] = ConvertOne(rgba[offset], rgba[offset + 1], rgba[offset + 2], isCr) - 128;
            }
        }
    }

    /// <summary>8×8 色度块 Vector128 采样（1×1，无降采样，用于 4:4:4）。</summary>
    public static void SampleBlock444Vector128(ReadOnlySpan<byte> rgba, int sourceStride, Span<int> block, bool isCr)
    {
        var redIndex = Vector128.Create<byte>((ReadOnlySpan<byte>)[0, 4, 8, 12, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80]);
        var greenIndex = Vector128.Create<byte>((ReadOnlySpan<byte>)[1, 5, 9, 13, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80]);
        var blueIndex = Vector128.Create<byte>((ReadOnlySpan<byte>)[2, 6, 10, 14, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80]);
        var wr = Vector128.Create(isCr ? 32768 : -11056);
        var wg = Vector128.Create(isCr ? -27440 : -21712);
        var wb = Vector128.Create(isCr ? -5328 : 32768);
        var round = Vector128.Create(Round);
        var bias = Vector128.Create(-128);
        ref var blockRef = ref MemoryMarshal.GetReference(block);

        for (var y = 0; y < 8; y++)
        {
            ref var row = ref MemoryMarshal.GetReference(rgba.Slice(y * sourceStride));
            for (var half = 0; half < 2; half++)
            {
                var value = Convert4(ref row, half * 16, redIndex, greenIndex, blueIndex, wr, wg, wb, round);
                Vector128.StoreUnsafe(Vector128.Add(value, bias), ref blockRef, (nuint)((y * 8) + (half * 4)));
            }
        }
    }

    /// <summary>
    /// 一次装配 16×16 MCU 区域同时产出 Cb 与 Cr 两个 8×8 块（2×2 降采样）。
    /// 与两次单分量调用逐值等价（同样的「先转换后平均」顺序），但 RGB 的宽化只做一次：
    /// 每 4 像素省 1 次向量装载、3 次 shuffle 与 3 次字节→int32 宽化。
    /// </summary>
    public static void SampleBlockDualVector128(ReadOnlySpan<byte> rgba, int sourceStride, Span<int> cbBlock, Span<int> crBlock)
    {
        var redIndex = Vector128.Create<byte>((ReadOnlySpan<byte>)[0, 4, 8, 12, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80]);
        var greenIndex = Vector128.Create<byte>((ReadOnlySpan<byte>)[1, 5, 9, 13, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80]);
        var blueIndex = Vector128.Create<byte>((ReadOnlySpan<byte>)[2, 6, 10, 14, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80]);
        var wrCb = Vector128.Create(-11056);
        var wgCb = Vector128.Create(-21712);
        var wbCb = Vector128.Create(32768);
        var wrCr = Vector128.Create(32768);
        var wgCr = Vector128.Create(-27440);
        var wbCr = Vector128.Create(-5328);
        var round = Vector128.Create(Round);
        var bias = Vector128.Create(-128);
        ref var cbRef = ref MemoryMarshal.GetReference(cbBlock);
        ref var crRef = ref MemoryMarshal.GetReference(crBlock);

        for (var y = 0; y < 8; y++)
        {
            ref var row0 = ref MemoryMarshal.GetReference(rgba.Slice(y * 2 * sourceStride));
            ref var row1 = ref MemoryMarshal.GetReference(rgba.Slice((y * 2 + 1) * sourceStride));
            for (var half = 0; half < 2; half++)
            {
                var offset = half * 32;
                Widen4(ref row0, offset, redIndex, greenIndex, blueIndex, out var r00, out var g00, out var b00);
                Widen4(ref row0, offset + 16, redIndex, greenIndex, blueIndex, out var r01, out var g01, out var b01);
                Widen4(ref row1, offset, redIndex, greenIndex, blueIndex, out var r10, out var g10, out var b10);
                Widen4(ref row1, offset + 16, redIndex, greenIndex, blueIndex, out var r11, out var g11, out var b11);

                var cb = Vector128.Add(
                    PairSums(
                        Modulate(r00, g00, b00, wrCb, wgCb, wbCb, round),
                        Modulate(r01, g01, b01, wrCb, wgCb, wbCb, round)),
                    PairSums(
                        Modulate(r10, g10, b10, wrCb, wgCb, wbCb, round),
                        Modulate(r11, g11, b11, wrCb, wgCb, wbCb, round)));
                var cr = Vector128.Add(
                    PairSums(
                        Modulate(r00, g00, b00, wrCr, wgCr, wbCr, round),
                        Modulate(r01, g01, b01, wrCr, wgCr, wbCr, round)),
                    PairSums(
                        Modulate(r10, g10, b10, wrCr, wgCr, wbCr, round),
                        Modulate(r11, g11, b11, wrCr, wgCr, wbCr, round)));

                var lane = (nuint)(y * 8 + half * 4);
                Vector128.StoreUnsafe(Vector128.Add(DivideBy4(cb), bias), ref cbRef, lane);
                Vector128.StoreUnsafe(Vector128.Add(DivideBy4(cr), bias), ref crRef, lane);
            }
        }
    }

    private static void Widen4(
        ref byte row, int byteOffset, Vector128<byte> redIndex, Vector128<byte> greenIndex, Vector128<byte> blueIndex,
        out Vector128<int> r, out Vector128<int> g, out Vector128<int> b)
    {
        var v = Vector128.LoadUnsafe(ref row, (nuint)byteOffset);
        r = WidenToInt32(Vector128.Shuffle(v, redIndex));
        g = WidenToInt32(Vector128.Shuffle(v, greenIndex));
        b = WidenToInt32(Vector128.Shuffle(v, blueIndex));
    }

    private static Vector128<int> Modulate(
        Vector128<int> r, Vector128<int> g, Vector128<int> b,
        Vector128<int> wr, Vector128<int> wg, Vector128<int> wb, Vector128<int> round) =>
        Vector128.ShiftRightArithmetic(
            Vector128.Add(Vector128.Add(Vector128.Add(Vector128.Multiply(r, wr), Vector128.Multiply(g, wg)), Vector128.Multiply(b, wb)), round),
            16);

    private static Vector128<int> Convert4(
        ref byte row, int byteOffset, Vector128<byte> redIndex, Vector128<byte> greenIndex, Vector128<byte> blueIndex,
        Vector128<int> wr, Vector128<int> wg, Vector128<int> wb, Vector128<int> round)
    {
        var v = Vector128.LoadUnsafe(ref row, (nuint)byteOffset);
        var r = WidenToInt32(Vector128.Shuffle(v, redIndex));
        var g = WidenToInt32(Vector128.Shuffle(v, greenIndex));
        var b = WidenToInt32(Vector128.Shuffle(v, blueIndex));
        var sum = Vector128.Add(Vector128.Add(Vector128.Multiply(r, wr), Vector128.Multiply(g, wg)), Vector128.Multiply(b, wb));
        return Vector128.ShiftRightArithmetic(Vector128.Add(sum, round), 16);
    }

    /// <summary>
    /// 两组各 4 个采样的相邻两两相加，输出 [a0+a1, a2+a3, b0+b1, b2+b3]。
    /// 即 phaddd 的语义，一条指令替代「两次 shuffle 配对 + 四次 GetElement 拼接」。
    /// </summary>
    private static Vector128<int> PairSums(Vector128<int> first, Vector128<int> second) =>
        Ssse3.HorizontalAdd(first, second);

    private static Vector128<int> DivideBy4(Vector128<int> value)    {
        var sign = Vector128.ShiftRightArithmetic(value, 31);
        return Vector128.ShiftRightArithmetic(Vector128.Add(value, Vector128.BitwiseAnd(sign, Vector128.Create(3))), 2);
    }

    private static Vector128<int> WidenToInt32(Vector128<byte> bytes) =>
        Vector128.WidenLower(Vector128.WidenLower(bytes)).AsInt32();

    private static int ConvertOne(byte r, byte g, byte b, bool isCr) =>
        isCr
            ? (32768 * r - 27440 * g - 5328 * b + Round) >> 16
            : (-11056 * r - 21712 * g + 32768 * b + Round) >> 16;
}
