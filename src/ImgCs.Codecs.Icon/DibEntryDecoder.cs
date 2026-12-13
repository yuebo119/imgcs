using System.Buffers.Binary;
using ImgCs.Core.Pixels;

namespace ImgCs.Codecs.Icon;

/// <summary>
/// ICO/CUR 内嵌 DIB 条目解码。与 <c>BmpCodec</c> 刻意分离：条目没有 BITMAPFILEHEADER，
/// 高度字段含 AND 掩码（真实高度 = 高度/2），1/4/8 位需把 AND 掩码转 alpha。
/// DIB 正高度表示自底向上存储，写出时按 <c>height-1-y</c> 翻转。
/// </summary>
internal static class DibEntryDecoder
{
    public static bool TryDecode(ReadOnlySpan<byte> entry, Span<byte> destination, int stride, int width, int height, out DecodeError error)
    {
        error = DecodeError.None;

        if (entry.Length < 40)
        {
            error = DecodeError.Truncated;
            return false;
        }

        var headerSize = BinaryPrimitives.ReadInt32LittleEndian(entry);
        if (headerSize is not (40 or 52 or 56 or 108 or 124))
        {
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        if (entry.Length < headerSize)
        {
            error = DecodeError.Truncated;
            return false;
        }

        var dibWidth = BinaryPrimitives.ReadInt32LittleEndian(entry[4..]);
        var dibHeight = BinaryPrimitives.ReadInt32LittleEndian(entry[8..]);
        var planes = BinaryPrimitives.ReadUInt16LittleEndian(entry[12..]);
        var bitCount = BinaryPrimitives.ReadUInt16LittleEndian(entry[14..]);
        var compression = BinaryPrimitives.ReadInt32LittleEndian(entry[16..]);
        var colorsUsed = BinaryPrimitives.ReadInt32LittleEndian(entry[32..]);

        if (dibWidth != width || dibHeight != height * 2 || planes != 1 || compression != 0)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        if (bitCount is not (1 or 4 or 8 or 16 or 24 or 32))
        {
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        var paletteCount = bitCount <= 8 ? (colorsUsed > 0 ? colorsUsed : 1 << bitCount) : 0;
        if (paletteCount > 256)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        var paletteOffset = headerSize;
        var xorOffset = paletteOffset + paletteCount * 4;
        var xorStride = (width * bitCount + 31) / 32 * 4;
        var xorSize = (long)xorStride * height;
        if (xorOffset < 0 || (long)xorOffset + xorSize > entry.Length)
        {
            error = DecodeError.Truncated;
            return false;
        }

        var andStride = (width + 31) / 32 * 4;
        var andOffset = (int)((long)xorOffset + xorSize);
        var hasAnd = (long)andOffset + (long)andStride * height <= entry.Length;

        var xor = entry.Slice(xorOffset, (int)xorSize);
        var ok = bitCount switch
        {
            24 => Decode24(xor, xorStride, destination, stride, width, height),
            32 => Decode32(xor, xorStride, destination, stride, width, height),
            16 => Decode16(xor, xorStride, destination, stride, width, height),
            8 or 4 or 1 => DecodeIndexed(xor, xorStride, entry, paletteOffset, paletteCount, destination, stride, width, height, bitCount),
            _ => false,
        };
        if (!ok)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        if (hasAnd)
        {
            var andMask = entry.Slice(andOffset, andStride * height);
            // TP06：32 位条目 alpha 全为 0 时，透明语义由 AND 掩码承担（格式惯例）：
            // 掩码置位为透明，未置位像素回退为不透明，否则合法图标整图全透明。
            ApplyMask(andMask, andStride, destination, stride, width, height,
                fillOpaque: bitCount == 32 && AllAlphaZero(destination, stride, width, height));
        }

        return true;
    }

    private static bool Decode24(ReadOnlySpan<byte> xor, int xorStride, Span<byte> destination, int stride, int width, int height)
    {
        for (var y = 0; y < height; y++)
        {
            var src = xor.Slice(y * xorStride, xorStride);
            var dst = destination.Slice((height - 1 - y) * stride, width * 4);
            PixelOps.Rgb24ToRgba(src, xorStride, dst, width * 4, width, 1, swapRedBlue: true);
        }

        return true;
    }

    private static bool Decode32(ReadOnlySpan<byte> xor, int xorStride, Span<byte> destination, int stride, int width, int height)
    {
        for (var y = 0; y < height; y++)
        {
            var src = xor.Slice(y * xorStride, xorStride);
            var dst = destination.Slice((height - 1 - y) * stride, width * 4);
            // 条目为 BGRA；RgbaToBgra 是自逆换序，对 BGRA 输入产出 RGBA，alpha 原位保留。
            PixelOps.RgbaToBgra(src, xorStride, dst, width * 4, width, 1);
        }

        return true;
    }

    private static bool Decode16(ReadOnlySpan<byte> xor, int xorStride, Span<byte> destination, int stride, int width, int height)
    {
        for (var y = 0; y < height; y++)
        {
            var src = xor.Slice(y * xorStride, xorStride);
            var dst = destination.Slice((height - 1 - y) * stride, width * 4);
            for (var x = 0; x < width; x++)
            {
                var value = (ushort)(src[x * 2] | src[x * 2 + 1] << 8);
                var r = (value >> 10) & 0x1F;
                var g = (value >> 5) & 0x1F;
                var b = value & 0x1F;
                dst[x * 4] = (byte)((r << 3) | (r >> 2));
                dst[x * 4 + 1] = (byte)((g << 3) | (g >> 2));
                dst[x * 4 + 2] = (byte)((b << 3) | (b >> 2));
                dst[x * 4 + 3] = 255;
            }
        }

        return true;
    }

    private static bool DecodeIndexed(ReadOnlySpan<byte> xor, int xorStride, ReadOnlySpan<byte> entry, int paletteOffset, int paletteCount, Span<byte> destination, int stride, int width, int height, int bitCount)
    {
        for (var y = 0; y < height; y++)
        {
            var src = xor.Slice(y * xorStride, xorStride);
            var dst = destination.Slice((height - 1 - y) * stride, width * 4);
            for (var x = 0; x < width; x++)
            {
                var index = bitCount switch
                {
                    8 => src[x],
                    4 => (src[x >> 1] >> ((x & 1) == 0 ? 4 : 0)) & 0xF,
                    _ => (src[x >> 3] >> (7 - (x & 7))) & 1,
                };
                if (index >= paletteCount)
                {
                    return false;
                }

                var p = paletteOffset + index * 4;
                dst[x * 4] = entry[p + 2];
                dst[x * 4 + 1] = entry[p + 1];
                dst[x * 4 + 2] = entry[p];
                dst[x * 4 + 3] = 255;
            }
        }

        return true;
    }

    private static bool AllAlphaZero(Span<byte> destination, int stride, int width, int height)
    {
        for (var y = 0; y < height; y++)
        {
            var row = destination.Slice(y * stride, width * 4);
            for (var x = 0; x < width; x++)
            {
                if (row[x * 4 + 3] != 0) return false;
            }
        }

        return true;
    }

    private static void ApplyMask(ReadOnlySpan<byte> and, int andStride, Span<byte> destination, int stride, int width, int height, bool fillOpaque = false)
    {
        for (var y = 0; y < height; y++)
        {
            var mask = and.Slice(y * andStride, andStride);
            var row = destination.Slice((height - 1 - y) * stride, width * 4);
            for (var x = 0; x < width; x++)
            {
                if (((mask[x >> 3] >> (7 - (x & 7))) & 1) != 0)
                {
                    row[x * 4 + 3] = 0;
                }
                else if (fillOpaque)
                {
                    row[x * 4 + 3] = 255;
                }
            }
        }
    }
}
