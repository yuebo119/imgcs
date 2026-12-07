// VP8 输出的 128 位路径：ARM64（Neon 原生宽度）与无 AVX2 的 x64 共用。
// 256 位路径与标量回退留在 Vp8Decoder.Output.cs；本文件从该文件按 file-size 门禁拆出。
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace ImgCs.Codecs.Webp.Vp8;

internal sealed partial class Vp8Decoder
{
    /// <summary>诊断：强制输出段走 Vector128 路径（本地验证 ARM 通用路径与 x64 对比用）。</summary>
    internal static bool PreferVector128;

    /// <summary>源样本按位复制成相邻对（128 位：低 8 字节有效）。</summary>
    private static readonly Vector128<byte> DuplicatePair128 = Vector128.Create<byte>(
        (ReadOnlySpan<byte>)[0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7]);

    private static readonly Vector128<ushort> WeightFirst128 = Vector128.Create<ushort>(
        (ReadOnlySpan<ushort>)[3, 1, 3, 1, 3, 1, 3, 1]);

    private static readonly Vector128<ushort> WeightSecond128 = Vector128.Create<ushort>(
        (ReadOnlySpan<ushort>)[1, 3, 1, 3, 1, 3, 1, 3]);

    private static readonly Vector128<ushort> Round2v128 = Vector128.Create((ushort)2);

    /// <summary>128 位路径：一批 4 个源样本产 8 个输出。</summary>
    private static void HorizontalUpsampleVector128(byte[] plane, int rowBase, byte[] destination, int width, int chromaWidth)
    {
        destination[0] = plane[rowBase];
        var available = plane.Length - rowBase;
        var x = 1;
        var k = 0;

        for (; x + 7 <= width && k + 8 <= available && k + 5 <= chromaWidth; k += 4, x += 8)
        {
            var raw = MemoryMarshal.Read<uint>(plane.AsSpan(rowBase + k));
            var rawNext = MemoryMarshal.Read<uint>(plane.AsSpan(rowBase + k + 1));
            var current = Vector128.WidenLower(
                Vector128.Shuffle(Vector128.Create(raw).AsByte(), DuplicatePair128));
            var next = Vector128.WidenLower(
                Vector128.Shuffle(Vector128.Create(rawNext).AsByte(), DuplicatePair128));
            var sum = Vector128.Add(
                Vector128.Add(
                    Vector128.Multiply(current, WeightFirst128),
                    Vector128.Multiply(next, WeightSecond128)),
                Round2v128);
            var result = Vector128.ShiftRightLogical(sum, 2);
            var packed = Vector128.Narrow(result, result);
            packed.GetLower().CopyTo(destination.AsSpan(x, 8));
        }

        for (; x < width; x++)
        {
            var x0 = (x - 1) >> 1;
            var fx = (x & 1) != 0 ? 1 : 3;
            var x1 = Math.Min(x0 + 1, chromaWidth - 1);
            if (x0 >= chromaWidth) x0 = chromaWidth - 1;
            destination[x] = (byte)((plane[rowBase + x0] * (4 - fx) + plane[rowBase + x1] * fx + 2) >> 2);
        }
    }

    /// <summary>128 位 YUV→RGBA：4 像素一批，每批正好一组 RGBA；返回已处理的像素数。</summary>
    private static int YuvToRgbaVector128(
        ReadOnlySpan<byte> y,
        ReadOnlySpan<byte> uTop,
        ReadOnlySpan<byte> uBottom,
        ReadOnlySpan<byte> vTop,
        ReadOnlySpan<byte> vBottom,
        int fy,
        Span<byte> destination,
        int pixelCount)
    {
        var interleave = Vector128.Create<byte>((ReadOnlySpan<byte>)[0, 4, 8, 12, 1, 5, 9, 13, 2, 6, 10, 14, 3, 7, 11, 15]);
        var offset16 = Vector128.Create(16);
        var mid = Vector128.Create(128);
        var k298 = Vector128.Create(298);
        var k409 = Vector128.Create(409);
        var k100 = Vector128.Create(100);
        var k208 = Vector128.Create(208);
        var k516 = Vector128.Create(516);
        var round = Vector128.Create(128);
        var roundChroma = Vector128.Create(2);
        var zero = Vector128<int>.Zero;
        var max = Vector128.Create(255);
        var alpha = Vector128.Create(255);
        var topWeight = Vector128.Create(4 - fy);
        var bottomWeight = Vector128.Create(fy);
        ref var dstRef = ref MemoryMarshal.GetReference(destination);

        var i = 0;
        for (; i + 4 <= pixelCount; i += 4)
        {
            var c = Vector128.Subtract(Load4ToInt32(y, i), offset16);

            var u = Vector128.ShiftRightArithmetic(
                Vector128.Add(
                    Vector128.Add(
                        Vector128.Multiply(Load4ToInt32(uTop, i), topWeight),
                        Vector128.Multiply(Load4ToInt32(uBottom, i), bottomWeight)),
                    roundChroma),
                2);
            var v = Vector128.ShiftRightArithmetic(
                Vector128.Add(
                    Vector128.Add(
                        Vector128.Multiply(Load4ToInt32(vTop, i), topWeight),
                        Vector128.Multiply(Load4ToInt32(vBottom, i), bottomWeight)),
                    roundChroma),
                2);

            var d = Vector128.Subtract(u, mid);
            var e = Vector128.Subtract(v, mid);

            var yTerm = Vector128.Multiply(c, k298);
            var r = Vector128.ShiftRightArithmetic(
                Vector128.Add(Vector128.Add(yTerm, Vector128.Multiply(e, k409)), round), 8);
            var g = Vector128.ShiftRightArithmetic(
                Vector128.Subtract(
                    Vector128.Subtract(Vector128.Add(yTerm, round), Vector128.Multiply(d, k100)),
                    Vector128.Multiply(e, k208)),
                8);
            var b = Vector128.ShiftRightArithmetic(
                Vector128.Add(Vector128.Add(yTerm, Vector128.Multiply(d, k516)), round), 8);

            r = Vector128.Min(Vector128.Max(r, zero), max);
            g = Vector128.Min(Vector128.Max(g, zero), max);
            b = Vector128.Min(Vector128.Max(b, zero), max);

            StoreRgba4(r, g, b, interleave, alpha, ref dstRef, i * 4);
        }

        return i;
    }

    /// <summary>读 4 字节扩为 4 个 int32（Vector128 路径；只用低 4 lane）。</summary>
    private static Vector128<int> Load4ToInt32(ReadOnlySpan<byte> source, int offset)
    {
        var raw = MemoryMarshal.Read<uint>(source.Slice(offset));
        var bytes = Vector128.Create(raw).AsByte();
        return Vector128.WidenLower(Vector128.WidenLower(bytes)).AsInt32();
    }
}
