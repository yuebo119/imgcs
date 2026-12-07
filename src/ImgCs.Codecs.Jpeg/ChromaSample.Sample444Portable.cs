// 4:4:4 色度采样的 128 位路径（ARM64 与无 AVX2 的 x64）。
// 从 Kernels/ChromaSample.cs 拆出（file-size 门禁），逻辑不变。
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace ImgCs.Codecs.Jpeg.Kernels;

internal static partial class ChromaSample
{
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

    /// <summary>8×8 块 4 像素一批：Convert4 复用主文件的通道提取与乘加。</summary>
    private static void SampleBlock444Vector128Portable(ReadOnlySpan<byte> rgba, int sourceStride, Span<int> block, bool isCr)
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
            for (var x = 0; x < 8; x += 4)
            {
                var value = Convert4(ref row, x * 4, redIndex, greenIndex, blueIndex, wr, wg, wb, round);
                Vector128.StoreUnsafe(Vector128.Add(value, bias), ref blockRef, (nuint)((y * 8) + x));
            }
        }
    }
}
