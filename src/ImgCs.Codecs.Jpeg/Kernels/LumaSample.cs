// 亮度采样（RGBA → 8×8 的 Y 块，整数 BT.601，块内值减 128）。
// 编码端生产路径的候选实现：沙盒准入后由 JpegEncoder 接入；三档输出逐字节一致。
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace ImgCs.Codecs.Jpeg.Kernels;

internal static class LumaSample
{
    private const int RWeight = 19595;
    private const int GWeight = 38470;
    private const int BWeight = 7471;
    private const int Round = 32768;

    /// <summary>按运行时能力选择实现（生产入口）。</summary>
    public static void SampleBlockAuto(ReadOnlySpan<byte> rgba, int sourceStride, Span<int> block)
    {
        if (Vector128.IsHardwareAccelerated) SampleBlockVector128(rgba, sourceStride, block);
        else SampleBlock(rgba, sourceStride, block);
    }

    /// <summary>8×8 块标量采样。sourceStride 为 RGBA 行跨度，目标按 8 宽紧凑写。</summary>
    public static void SampleBlock(ReadOnlySpan<byte> rgba, int sourceStride, Span<int> block)
    {
        for (var y = 0; y < 8; y++)
        {
            var row = y * sourceStride;
            var target = y * 8;
            for (var x = 0; x < 8; x++)
            {
                var offset = row + x * 4;
                block[target + x] = ((RWeight * rgba[offset] + GWeight * rgba[offset + 1] + BWeight * rgba[offset + 2] + Round) >> 16) - 128;
            }
        }
    }

    /// <summary>8×8 块 Vector128 采样：每次 4 像素，shuffle 分离 R/G/B 后逐像素 32 位乘加。</summary>
    public static void SampleBlockVector128(ReadOnlySpan<byte> rgba, int sourceStride, Span<int> block)
    {
        var redIndex = Vector128.Create<byte>((ReadOnlySpan<byte>)[0, 4, 8, 12, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80]);
        var greenIndex = Vector128.Create<byte>((ReadOnlySpan<byte>)[1, 5, 9, 13, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80]);
        var blueIndex = Vector128.Create<byte>((ReadOnlySpan<byte>)[2, 6, 10, 14, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80]);
        var rWeight = Vector256.Create((uint)RWeight);
        var gWeight = Vector256.Create((uint)GWeight);
        var bWeight = Vector256.Create((uint)BWeight);
        var round = Vector256.Create((uint)Round);
        var bias = Vector256.Create(-128);

        for (var y = 0; y < 8; y++)
        {
            ref var srcRef = ref MemoryMarshal.GetReference(rgba.Slice(y * sourceStride));
            var target = y * 8;
            for (var half = 0; half < 2; half++)
            {
                var offset = half * 16;
                var v = Vector128.LoadUnsafe(ref srcRef, (nuint)offset);
                var r = WidenToUInt32(Vector128.Shuffle(v, redIndex));
                var g = WidenToUInt32(Vector128.Shuffle(v, greenIndex));
                var b = WidenToUInt32(Vector128.Shuffle(v, blueIndex));
                var sum = Vector256.Add(Vector256.Add(Vector256.Multiply(r, rWeight), Vector256.Multiply(g, gWeight)),
                    Vector256.Add(Vector256.Multiply(b, bWeight), round));
                var luma = Vector256.Add(Vector256.ShiftRightLogical(sum, 16).AsInt32(), bias);
                // 只前 4 lane 有效（本半批 4 像素）
                luma.GetLower().StoreUnsafe(ref MemoryMarshal.GetReference(block), (nuint)(target + half * 4));
            }
        }
    }

    /// <summary>字节零扩展为 32 位。AVX2 用单条 vpmovzxbd，否则两次 WidenLower。</summary>
    private static Vector256<uint> WidenToUInt32(Vector128<byte> bytes) =>
        UseAvx2Widen && Avx2.IsSupported
            ? Avx2.ConvertToVector256Int32(bytes).AsUInt32()
            : Vector128.WidenLower(Vector128.WidenLower(bytes)).AsUInt32().ToVector256();

    /// <summary>诊断开关：两态对比用（--kernel luma-widen）。</summary>
    internal static bool UseAvx2Widen = true;
}
