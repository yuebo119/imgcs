// VP8L 逆变换：减绿与色彩变换（块级 element + 向量化，重复性冗余族 12.3×）。
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using ImgCs.Core.Simd;

namespace ImgCs.Codecs.Webp;

internal static partial class Vp8lDecoder
{
    private static void InverseSubtractGreen(Span<uint> pixels)
    {
        if (SubtractGreenSimdEnabled && SimdCaps.Vector256Accelerated)
        {
            // T-F18：8 像素一批（g/r/b 各一条移位 + 加法 + 掩码，重组一次写回）。
            // BL-143 只证伪过「减绿与末尾换序融合」；这里是独立的批处理形态。
            var low = Vector256.Create(0xFFu);
            var keep = Vector256.Create(0xFF00FF00u);
            ref var pixelRef = ref MemoryMarshal.GetReference(pixels);
            var i = 0;
            for (; i + 8 <= pixels.Length; i += 8)
            {
                var v = Vector256.LoadUnsafe(ref pixelRef, (nuint)i);
                var green = Vector256.ShiftRightLogical(v, 8) & low;
                var red = (Vector256.ShiftRightLogical(v, 16) + green) & low;
                var blue = (v + green) & low;
                Vector256.StoreUnsafe((v & keep) | Vector256.ShiftLeft(red, 16) | blue, ref pixelRef, (nuint)i);
            }

            for (; i < pixels.Length; i++)
            {
                var argb = pixels[i];
                var green = (argb >> 8) & 0xFF;
                var red = ((argb >> 16) + green) & 0xFF;
                var blue = (argb + green) & 0xFF;
                pixels[i] = (argb & 0xFF00FF00) | (uint)(red << 16) | (uint)blue;
            }

            return;
        }

        for (var i = 0; i < pixels.Length; i++)
        {
            var argb = pixels[i];
            var green = (argb >> 8) & 0xFF;
            var red = ((argb >> 16) + green) & 0xFF;
            var blue = (argb + green) & 0xFF;
            pixels[i] = (argb & 0xFF00FF00) | (uint)(red << 16) | (uint)blue;
        }
    }

    private static void InverseColor(Span<uint> pixels, int width, int height, Transform transform)
    {
        var sizeBits = transform.Bits;
        var blockWidth = (width + (1 << sizeBits) - 1) >> sizeBits;
        var data = transform.Data;
        var dataLength = data.Length;
        var simd = ColorSimdEnabled && SimdCaps.Avx2;

        for (var y = 0; y < height; y++)
        {
            var rowStart = y * width;
            var blockRow = (y >> sizeBits) * blockWidth;
            var x = 0;
            while (x < width)
            {
                var block = blockRow + (x >> sizeBits);
                var blockEnd = Math.Min(((x >> sizeBits) + 1) << sizeBits, width);
                if (block >= dataLength)
                {
                    x = blockEnd;
                    continue;
                }

                // element 在整块内不变：旧形态每像素重算一次块索引并重读，16 个像素查 16 次。
                var element = data[block];
                var g2r = (sbyte)(int)(element & 0xFF);
                var g2b = (sbyte)(int)((element >> 8) & 0xFF);
                var r2b = (sbyte)(int)((element >> 16) & 0xFF);

                if (simd)
                {
                    var vg2r = Vector256.Create((int)g2r);
                    var vg2b = Vector256.Create((int)g2b);
                    var vr2b = Vector256.Create((int)r2b);
                    var lowByte = Vector256.Create(0xFF);
                    var lowByteU = Vector256.Create(0xFFu);
                    var keepU = Vector256.Create(0xFF00FF00u);
                    ref var pixelRef = ref MemoryMarshal.GetReference(pixels);
                    var i = x;
                    for (; i + 8 <= blockEnd; i += 8)
                    {
                        var v = Vector256.LoadUnsafe(ref pixelRef, (nuint)(rowStart + i));
                        var green = Vector256.ShiftRightLogical(v, 8) & lowByteU;
                        var red = Vector256.ShiftRightLogical(v, 16) & lowByteU;
                        var blue = v & lowByteU;
                        var sg = Vector256.ShiftRightArithmetic(Vector256.ShiftLeft(green, 24).AsInt32(), 24);
                        var newRed = (red.AsInt32()
                            + Vector256.ShiftRightArithmetic(Avx2.MultiplyLow(vg2r, sg), 5)) & lowByte;
                        var sr = Vector256.ShiftRightArithmetic(Vector256.ShiftLeft(newRed.AsUInt32(), 24).AsInt32(), 24);
                        var newBlue = (blue.AsInt32()
                            + Vector256.ShiftRightArithmetic(Avx2.MultiplyLow(vg2b, sg), 5)
                            + Vector256.ShiftRightArithmetic(Avx2.MultiplyLow(vr2b, sr), 5)) & lowByte;
                        var result = (v & keepU)
                            | Vector256.ShiftLeft(newRed.AsUInt32(), 16)
                            | newBlue.AsUInt32();
                        Vector256.StoreUnsafe(result, ref pixelRef, (nuint)(rowStart + i));
                    }

                    for (; i < blockEnd; i++)
                    {
                        ScalarColor(pixels, rowStart + i, g2r, g2b, r2b);
                    }
                }
                else
                {
                    for (var i = x; i < blockEnd; i++)
                    {
                        ScalarColor(pixels, rowStart + i, g2r, g2b, r2b);
                    }
                }

                x = blockEnd;
            }
        }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static void ScalarColor(Span<uint> pixels, int index, sbyte g2r, sbyte g2b, sbyte r2b)
    {
        var argb = pixels[index];
        var green = (int)((argb >> 8) & 0xFF);
        var red = (int)((argb >> 16) & 0xFF);
        var blue = (int)argb & 0xFF;
        var newRed = (red + ColorDelta(g2r, green)) & 0xFF;
        var newBlue = (blue + ColorDelta(g2b, green) + ColorDelta(r2b, newRed)) & 0xFF;
        pixels[index] = (argb & 0xFF00FF00) | (uint)(newRed << 16) | (uint)newBlue;
    }

    private static int ColorDelta(sbyte transform, int color)
    {
        var c = (sbyte)color;
        return (transform * c) >> 5;
    }
}
