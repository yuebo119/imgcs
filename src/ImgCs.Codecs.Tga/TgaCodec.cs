// TGA 编解码（Truevision TGA）：类型 1/2/3/9/10/11，灰度/调色板/真彩，RLE；类型 32/33（Huffman/Delta）显式不支持。
using ImgCs.Core.Pixels;

namespace ImgCs.Codecs.Tga;

internal static class TgaCodec
{
    public static bool TryReadInfo(ReadOnlySpan<byte> data, out ImageInfo info, out DecodeError error)
    {
        info = default;
        if (!TryParseHeader(data, out var header, out error)) return false;

        info = new ImageInfo(ImageFormat.Tga, header.Width, header.Height, (byte)header.BitsPerPixel, header.HasAlpha, isInterlaced: false);
        return true;
    }

    public static bool TryDecodeInto(ReadOnlySpan<byte> data, Span<byte> destination, int stride, out ImageInfo info, out DecodeError error)
    {
        info = default;
        if (!TryParseHeader(data, out var header, out error)) return false;

        info = new ImageInfo(ImageFormat.Tga, header.Width, header.Height, (byte)header.BitsPerPixel, header.HasAlpha, isInterlaced: false);

        var required = (long)stride * (header.Height - 1) + header.Width * 4L;
        if (stride < header.Width * 4 || destination.Length < required)
        {
            error = DecodeError.DestinationTooSmall;
            return false;
        }

        return Decode(data, header, destination, stride, out error);
    }

    public static int GetMaxEncodedSize(int width, int height) => 18 + width * height * 5 + height * 6 + 1024;

    public static bool TryEncode(ReadOnlySpan<byte> rgba, int width, int height, int sourceStride, TgaEncodeOptions options, Span<byte> destination, out int bytesWritten, out EncodeError error)
    {
        bytesWritten = 0;
        error = EncodeError.None;

        var hasAlpha = PixelOps.HasAlpha(rgba, sourceStride, width, height);

        var bpp = hasAlpha ? 32 : 24;
        var headerSize = 18;
        if (destination.Length < headerSize)
        {
            error = EncodeError.BufferTooSmall;
            bytesWritten = GetMaxEncodedSize(width, height);
            return false;
        }

        destination[0] = 0; // 无 ID 字段
        destination[1] = 0; // 无颜色表
        destination[2] = options.UseRle ? (byte)10 : (byte)2;
        destination[12] = (byte)width;
        destination[13] = (byte)(width >> 8);
        destination[14] = (byte)height;
        destination[15] = (byte)(height >> 8);
        destination[16] = (byte)bpp;
        destination[17] = (byte)(0x20 | (bpp == 32 ? 8 : 0)); // 顶行优先 + 属性位

        var position = headerSize;
        var pixelBytes = bpp / 8;

        for (var y = 0; y < height; y++)
        {
            var row = rgba.Slice(y * sourceStride, width * 4);
            if (!options.UseRle)
            {
                var rowBytes = width * (bpp / 8);
                if (position + rowBytes > destination.Length) return TooSmall(destination.Length, out bytesWritten, out error);
                if (bpp == 24) PixelOps.RgbaToBgr(row, width * 4, destination[position..], rowBytes, width, 1);
                else PixelOps.RgbaToBgra(row, width * 4, destination[position..], rowBytes, width, 1);
                position += rowBytes;
                continue;
            }

            var x = 0;
            while (x < width)
            {
                if (!options.UseRle)
                {
                    position = WritePixel(destination, position, row, x, bpp, ref error);
                    if (error != EncodeError.None) return false;
                    x++;
                    continue;
                }

                // 统计同像素游程（最多 128）
                var run = 1;
                while (x + run < width && run < 128 && SamePixel(row, x, x + run)) run++;

                if (run >= 2)
                {
                    if (position + 1 + pixelBytes > destination.Length) return TooSmall(destination.Length, out bytesWritten, out error);
                    destination[position++] = (byte)(0x80 | (run - 1));
                    position = WritePixel(destination, position, row, x, bpp, ref error);
                    x += run;
                }
                else
                {
                    // 原始包：连续不同像素（最多 128）
                    var raw = 1;
                    while (x + raw < width && raw < 128 && !SamePixel(row, x + raw - 1, x + raw)) raw++;
                    if (position + 1 + raw * pixelBytes > destination.Length) return TooSmall(destination.Length, out bytesWritten, out error);
                    destination[position++] = (byte)(raw - 1);
                    for (var i = 0; i < raw; i++)
                    {
                        position = WritePixel(destination, position, row, x + i, bpp, ref error);
                    }

                    x += raw;
                }
            }
        }

        bytesWritten = position;
        return true;
    }

    private static bool TooSmall(int length, out int required, out EncodeError error)
    {
        _ = length;
        required = 0;
        error = EncodeError.BufferTooSmall;
        return false;
    }

    private static int WritePixel(Span<byte> destination, int position, ReadOnlySpan<byte> row, int x, int bpp, ref EncodeError error)
    {
        if (position + (bpp == 32 ? 4 : 3) > destination.Length)
        {
            error = EncodeError.BufferTooSmall;
            return position;
        }

        destination[position++] = row[x * 4 + 2];
        destination[position++] = row[x * 4 + 1];
        destination[position++] = row[x * 4];
        if (bpp == 32) destination[position++] = row[x * 4 + 3];
        return position;
    }

    private static bool SamePixel(ReadOnlySpan<byte> row, int a, int b) =>
        row[a * 4] == row[b * 4] && row[a * 4 + 1] == row[b * 4 + 1] &&
        row[a * 4 + 2] == row[b * 4 + 2] && row[a * 4 + 3] == row[b * 4 + 3];

    private sealed class Header
    {
        public int ImageType;
        public int ColorMapFirst;
        public int ColorMapLength;
        public int ColorMapEntryBits;
        public int Width;
        public int Height;
        public int BitsPerPixel;
        public int Descriptor;
        public int IdLength;
        public bool HasAlpha;
    }

    private static bool TryParseHeader(ReadOnlySpan<byte> data, out Header header, out DecodeError error)
    {
        header = new Header();
        error = DecodeError.None;

        if (data.Length < 18)
        {
            error = DecodeError.Truncated;
            return false;
        }

        var imageType = data[2];
        if (imageType is 32 or 33)
        {
            error = DecodeError.UnsupportedFeature; // Huffman/Delta 压缩，首版不做
            return false;
        }

        if (imageType is not (1 or 2 or 3 or 9 or 10 or 11))
        {
            error = DecodeError.InvalidData;
            return false;
        }

        var colorMapType = data[1];
        if (colorMapType > 1) { error = DecodeError.InvalidData; return false; }
        if ((imageType is 1 or 9) && colorMapType != 1) { error = DecodeError.InvalidData; return false; }

        var width = data[12] | data[13] << 8;
        var height = data[14] | data[15] << 8;
        var bitsPerPixel = data[16];
        var descriptor = data[17];

        if (width <= 0 || height <= 0) { error = DecodeError.InvalidData; return false; }
        if (!ImageLimits.IsValid(width, height)) { error = DecodeError.DimensionTooLarge; return false; }
        if ((descriptor & 0xC0) != 0) { error = DecodeError.InvalidData; return false; }

        if (imageType is 1 or 9)
        {
            if (bitsPerPixel is not (8 or 16)) { error = DecodeError.UnsupportedFeature; return false; }
        }
        else if (imageType is 3 or 11)
        {
            if (bitsPerPixel is not (8 or 16)) { error = DecodeError.UnsupportedFeature; return false; }
        }
        else if (bitsPerPixel is not (15 or 16 or 24 or 32))
        {
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        header.ImageType = imageType;
        header.ColorMapFirst = data[3] | data[4] << 8;
        header.ColorMapLength = data[5] | data[6] << 8;
        header.ColorMapEntryBits = data[7];
        header.Width = width;
        header.Height = height;
        header.BitsPerPixel = bitsPerPixel;
        header.Descriptor = descriptor;
        header.IdLength = data[0];
        var attributeBits = descriptor & 0x0F;
        header.HasAlpha = attributeBits > 0 || bitsPerPixel == 32;

        return true;
    }

    private static bool Decode(ReadOnlySpan<byte> data, Header header, Span<byte> destination, int stride, out DecodeError error)
    {
        error = DecodeError.None;

        var position = 18 + header.IdLength;
        if (position > data.Length) { error = DecodeError.Truncated; return false; }

        var colorMap = ReadOnlySpan<byte>.Empty;
        var colorMapEntryBytes = 0;
        if (header.ColorMapLength > 0)
        {
            colorMapEntryBytes = Math.Max(1, (header.ColorMapEntryBits + 7) / 8);
            var mapBytes = header.ColorMapLength * colorMapEntryBytes;
            if (position + mapBytes > data.Length) { error = DecodeError.Truncated; return false; }
            colorMap = data.Slice(position, mapBytes);
            position += mapBytes;
        }

        var pixelBytes = Math.Max(1, (header.BitsPerPixel + 7) / 8);
        var rle = header.ImageType is 9 or 10 or 11;
        var rightToLeft = (header.Descriptor & 0x10) != 0;
        var topToBottom = (header.Descriptor & 0x20) != 0;
        var totalPixels = (long)header.Width * header.Height;

        // 常见形态：24/32 位真彩、非 RLE、左上原点——按行直接展开，避免逐像素分派
        if (!rle && header.ImageType == 2 && header.BitsPerPixel is 24 or 32)
        {
            if (position + totalPixels * pixelBytes > data.Length) { error = DecodeError.Truncated; return false; }
            var source = data.Slice((int)position);
            for (var y = 0; y < header.Height; y++)
            {
                var targetRow = topToBottom ? y : header.Height - 1 - y;
                var target = destination.Slice(targetRow * stride, header.Width * 4);
                var sourceOffset = y * header.Width * pixelBytes;
                var targetOffset = 0;
                if (pixelBytes == 3 && !rightToLeft)
                {
                    PixelOps.Rgb24ToRgba(source[sourceOffset..], header.Width * 3, target, header.Width * 4, header.Width, 1, swapRedBlue: true);
                    continue;
                }

                if (pixelBytes == 3)
                {
                    for (var x = 0; x < header.Width; x++)
                    {
                        var targetIndex = rightToLeft ? (header.Width - 1 - x) * 4 : targetOffset;
                        target[targetIndex] = source[sourceOffset + 2];
                        target[targetIndex + 1] = source[sourceOffset + 1];
                        target[targetIndex + 2] = source[sourceOffset];
                        target[targetIndex + 3] = 255;
                        sourceOffset += 3;
                        targetOffset += 4;
                    }
                }
                else
                {
                    for (var x = 0; x < header.Width; x++)
                    {
                        var targetIndex = rightToLeft ? (header.Width - 1 - x) * 4 : targetOffset;
                        target[targetIndex] = source[sourceOffset + 2];
                        target[targetIndex + 1] = source[sourceOffset + 1];
                        target[targetIndex + 2] = source[sourceOffset];
                        target[targetIndex + 3] = source[sourceOffset + 3];
                        sourceOffset += 4;
                        targetOffset += 4;
                    }
                }
            }

            return true;
        }

        var pixel = 0L;
        var row = 0;
        var col = 0;
        while (pixel < totalPixels)
        {
            var runLength = 1;
            var isRun = false;
            if (rle)
            {
                if (position >= data.Length) { error = DecodeError.Truncated; return false; }
                var packet = data[position++];
                runLength = (packet & 0x7F) + 1;
                isRun = (packet & 0x80) != 0;
            }

            if (isRun)
            {
                if (position + pixelBytes > data.Length) { error = DecodeError.Truncated; return false; }
                var rgba = ReadPixel(header, data.Slice(position, pixelBytes), colorMap, colorMapEntryBytes);
                position += pixelBytes;
                for (var i = 0; i < runLength && pixel < totalPixels; i++, pixel++)
                {
                    WritePixelAt(header, destination, stride, row, col, rgba, rightToLeft, topToBottom);
                    if (++col == header.Width)
                    {
                        col = 0;
                        row++;
                    }
                }
            }
            else
            {
                for (var i = 0; i < runLength && pixel < totalPixels; i++, pixel++)
                {
                    if (position + pixelBytes > data.Length) { error = DecodeError.Truncated; return false; }
                    var rgba = ReadPixel(header, data.Slice(position, pixelBytes), colorMap, colorMapEntryBytes);
                    position += pixelBytes;
                    WritePixelAt(header, destination, stride, row, col, rgba, rightToLeft, topToBottom);
                    if (++col == header.Width)
                    {
                        col = 0;
                        row++;
                    }
                }
            }
        }

        return true;
    }

    private static (byte R, byte G, byte B, byte A) ReadPixel(Header header, ReadOnlySpan<byte> source, ReadOnlySpan<byte> colorMap, int colorMapEntryBytes)
    {
        switch (header.ImageType)
        {
            case 1:
            case 9:
            {
                var index = header.BitsPerPixel == 16 ? source[0] | source[1] << 8 : source[0];
                index -= header.ColorMapFirst;
                if (index < 0 || index >= header.ColorMapLength) return (0, 0, 0, 255);
                var entry = colorMap.Slice(index * colorMapEntryBytes, colorMapEntryBytes);
                return colorMapEntryBytes switch
                {
                    2 => Decode16(entry[0] | entry[1] << 8),
                    4 => (entry[2], entry[1], entry[0], entry[3]),
                    _ => (entry[2], entry[1], entry[0], (byte)255),
                };
            }

            case 3:
            case 11:
                return header.BitsPerPixel == 16
                    ? (source[0], source[0], source[0], source[1])
                    : (source[0], source[0], source[0], (byte)255);

            default:
                return header.BitsPerPixel switch
                {
                    15 or 16 => Decode16(source[0] | source[1] << 8),
                    24 => (source[2], source[1], source[0], 255),
                    _ => (source[2], source[1], source[0], source[3]),
                };
        }
    }

    private static (byte R, byte G, byte B, byte A) Decode16(int value)
    {
        var r = (value >> 10) & 0x1F;
        var g = (value >> 5) & 0x1F;
        var b = value & 0x1F;
        var a = (byte)255; // TGA 16 位属性位按不透明处理
        return ((byte)((r * 255 + 15) / 31), (byte)((g * 255 + 15) / 31), (byte)((b * 255 + 15) / 31), a);
    }

    private static void WritePixelAt(Header header, Span<byte> destination, int stride, int row, int col, (byte R, byte G, byte B, byte A) color, bool rightToLeft, bool topToBottom)
    {
        var x = rightToLeft ? header.Width - 1 - col : col;
        var y = topToBottom ? row : header.Height - 1 - row;

        var offset = y * stride + x * 4;
        destination[offset] = color.R;
        destination[offset + 1] = color.G;
        destination[offset + 2] = color.B;
        destination[offset + 3] = header.HasAlpha ? color.A : (byte)255;
    }
}
