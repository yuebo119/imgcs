// 渐进式 JPEG 的符号扩展、重启标记处理与末遍重建（反量化 + IDCT + 写出到条带）。
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using ImgCs.Codecs.Jpeg.Kernels;
using ImgCs.Core;

namespace ImgCs.Codecs.Jpeg;

internal static partial class JpegProgressiveDecoder
{
    private static int Extend(int bits, int size)
    {
        // 无分支符号扩展（同 JpegDecoder.Extend，BL-116）：progressive 的 Extend 调用稀疏（eobRun 跳块），
        // 收益近中性，但保持两份实现一致、无害。
        var s = bits >> (size - 1);
        return bits - ((s - 1) & ((1 << size) - 1));
    }

    private static bool Restart(ref EntropyBitReader reader, ref ReadOnlySpan<byte> entropy, int[] dcPredictors, ref int eobRun, out DecodeError error)
    {
        error = DecodeError.None;
        var position = reader.AlignToByteAndGetPosition();

        if (position + 1 >= entropy.Length || entropy[position] != 0xFF ||
            entropy[position + 1] is < 0xD0 or > 0xD7)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        Array.Clear(dcPredictors);
        eobRun = 0;
        entropy = entropy[(position + 2)..];
        reader = new EntropyBitReader(entropy);
        return true;
    }

    private static void ReconstructMcuRow(JpegFile file, ComponentPlane[] planes, int[][] coefficients, int[][] quantNatural, int mcuRow, int[] scratch)
    {
        var frame = file.Frame;

        for (var c = 0; c < planes.Length; c++)
        {
            var component = frame.Components[c];
            var plane = planes[c];
            var source = coefficients[c];
            var quantNat = quantNatural[c];
            var blocksWide = plane.BlocksWide;
            var strip = plane.Slot(mcuRow);

            for (var by = 0; by < component.VerticalSampling; by++)
            {
                var destinationOffset = by * 8 * plane.StripStride;
                for (var bx = 0; bx < blocksWide; bx++)
                {
                    var blockIndex = (mcuRow * component.VerticalSampling + by) * blocksWide + bx;
                    var block = source.AsSpan(blockIndex * 64, 64);
                    var destination = destinationOffset + bx * 8;
                    // 与基线路径同源：AVX2 下走 8 列并行版（与 FastIdct 逐字节一致），否则回退矩阵法。
                    // JP-N1（2026-11-30）：AVX2 路径把反量化融合进 IDCT 入口，省掉每块 256 B 的
                    // scratch 中转（Dequantize 8 次 store + Transform 8 次 load）；沙盒
                    // jpeg-dequant-fuse-ab 16384 块 B/A 0.906-0.911，产物逐字节一致。
                    if (IdctVector.IsSupported)
                    {
                        IdctVector.TransformDequant(block, quantNat, strip, destination, plane.StripStride);
                    }
                    else
                    {
                        var dequantized = scratch.AsSpan(64, 64);
                        Dequantize(block, quantNat, dequantized);
                        Idct.Transform(dequantized, scratch.AsSpan(0, 64), strip, destination, plane.StripStride);
                    }
                }
            }
        }
    }

    /// <summary>
    /// 反量化：系数与量化表均按 natural 序。AVX2 可用时 8 系数一批向量乘（沙盒 5.0–5.6×，逐值一致），
    /// 否则退化为标量直乘（自然序，无 ZigZag 查表）。
    /// </summary>
    private static void Dequantize(ReadOnlySpan<int> coefficients, ReadOnlySpan<int> quantNatural, Span<int> destination)
    {
        if (Vector256.IsHardwareAccelerated)
        {
            ref var c0 = ref MemoryMarshal.GetReference(coefficients);
            ref var q0 = ref MemoryMarshal.GetReference(quantNatural);
            ref var d0 = ref MemoryMarshal.GetReference(destination);
            for (var i = 0; i < 64; i += 8)
            {
                var c = Vector256.LoadUnsafe(ref c0, (nuint)i);
                var q = Vector256.LoadUnsafe(ref q0, (nuint)i);
                (c * q).StoreUnsafe(ref d0, (nuint)i);
            }
        }
        else
        {
            for (var i = 0; i < 64; i++)
            {
                destination[i] = coefficients[i] * quantNatural[i];
            }
        }
    }
}
