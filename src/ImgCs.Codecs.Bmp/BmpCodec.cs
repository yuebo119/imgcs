// BMP 编解码（Microsoft 位图格式）：1/4/8/16/24/32 位，未压缩 / RLE4 / RLE8 / 位域；编码 24/32 位未压缩。
using ImgCs.Core;
using ImgCs.Core.Pixels;

namespace ImgCs.Codecs.Bmp;

internal static class BmpCodec
{
    public static bool TryDecode(in DecodeRequest request, out DecodeResult result)
    {
        if (!TryParseHeader(request.Input, out var header, out var error))
        {
            result = DecodeResult.Failure(error);
            return false;
        }

        var info = new ImageInfo(ImageFormat.Bmp, header.Width, header.Height, (byte)(header.BitsPerPixel <= 8 ? header.BitsPerPixel : 8), header.HasAlpha, isInterlaced: false);
        if (!request.TryPrepare(info, out var destination, out var allocatedRgba, out error))
        {
            result = DecodeResult.Failure(error);
            return false;
        }

        if (request.Mode == DecodeMode.InfoOnly)
        {
            result = new DecodeResult(info, DecodeError.None, allocatedRgba);
            return true;
        }

        var decoded = header.Compression switch
        {
            0 or 3 or 6 => DecodeUncompressed(request.Input, header, destination.Pixels, destination.Stride, out error),
            1 => DecodeRle8(request.Input, header, destination.Pixels, destination.Stride, out error),
            2 => DecodeRle4(request.Input, header, destination.Pixels, destination.Stride, out error),
            _ => Fail(DecodeError.UnsupportedFeature, out error),
        };
        result = decoded ? new DecodeResult(info, DecodeError.None, allocatedRgba) : DecodeResult.Failure(error);
        return decoded;
    }

    public static int GetMaxEncodedSize(int width, int height) => 14 + 124 + width * height * 4 + height * 4 + 16;

    public static bool TryEncode(in EncodeRequest<BmpEncodeOptions> request, out EncodeResult result)
    {
        if (!request.TryPrepare(out var error))
        {
            result = EncodeResult.Failure(error);
            return false;
        }

        var encoded = EncodeCore(in request, out var bytesWritten, out error);
        result = new EncodeResult(bytesWritten, error);
        return encoded;
    }

    private static bool EncodeCore(in EncodeRequest<BmpEncodeOptions> request, out int bytesWritten, out EncodeError error)
    {
        bytesWritten = 0;
        error = EncodeError.None;
        var rgba = request.Source.Pixels;
        var width = request.Source.Width;
        var height = request.Source.Height;
        var sourceStride = request.Source.Stride;
        var options = request.Options;
        var destination = request.Destination;

        var use32 = options.Force32Bit;
        if (!use32) use32 = PixelOps.HasAlpha(rgba, sourceStride, width, height);

        var bitsPerPixel = use32 ? 32 : 24;
        var rowBytes = (width * bitsPerPixel + 31) / 32 * 4;
        var pixelBytes = rowBytes * height;
        var total = 14 + 40 + pixelBytes;
        if (destination.Length < total)
        {
            bytesWritten = total;
            error = EncodeError.DestinationTooSmall;
            return false;
        }

        destination[0] = (byte)'B';
        destination[1] = (byte)'M';
        WriteInt32(destination, 2, total);
        WriteInt32(destination, 10, 54);
        WriteInt32(destination, 14, 40);
        WriteInt32(destination, 18, width);
        WriteInt32(destination, 22, height);
        WriteInt16(destination, 26, 1);
        WriteInt16(destination, 28, (short)bitsPerPixel);
        WriteInt32(destination, 34, pixelBytes);
        WriteInt32(destination, 38, 2835); // 72 DPI
        WriteInt32(destination, 42, 2835);

        for (var y = 0; y < height; y++)
        {
            var source = rgba.Slice((height - 1 - y) * sourceStride, width * 4);
            var offset = 54 + y * rowBytes;
            if (use32) PixelOps.RgbaToBgra(source, width * 4, destination[offset..], rowBytes, width, 1);
            else PixelOps.RgbaToBgr(source, width * 4, destination[offset..], rowBytes, width, 1);
        }

        bytesWritten = total;
        return true;
    }

    private static bool Fail(DecodeError code, out DecodeError error)
    {
        error = code;
        return false;
    }

    private readonly struct Header
    {
        public readonly int Width;
        public readonly int Height;
        public readonly int BitsPerPixel;
        public readonly int Compression;
        public readonly int PixelOffset;
        public readonly int PaletteOffset;
        public readonly int PaletteCount;
        public readonly int PaletteEntrySize;
        public readonly bool HasAlpha;
        public readonly uint RedMask;
        public readonly uint GreenMask;
        public readonly uint BlueMask;
        public readonly uint AlphaMask;
        public readonly bool TopDown;

        public Header(int width, int height, int bitsPerPixel, int compression, int pixelOffset, int paletteOffset, int paletteCount, int paletteEntrySize, bool hasAlpha, uint redMask, uint greenMask, uint blueMask, uint alphaMask, bool topDown)
        {
            Width = width;
            Height = height;
            BitsPerPixel = bitsPerPixel;
            Compression = compression;
            PixelOffset = pixelOffset;
            PaletteOffset = paletteOffset;
            PaletteCount = paletteCount;
            PaletteEntrySize = paletteEntrySize;
            HasAlpha = hasAlpha;
            RedMask = redMask;
            GreenMask = greenMask;
            BlueMask = blueMask;
            AlphaMask = alphaMask;
            TopDown = topDown;
        }
    }

    private static bool TryParseHeader(ReadOnlySpan<byte> data, out Header header, out DecodeError error)
    {
        header = default;
        error = DecodeError.None;

        if (data.Length < 26 || data[0] != (byte)'B' || data[1] != (byte)'M')
        {
            error = DecodeError.InvalidSignature;
            return false;
        }

        var pixelOffset = ReadInt32(data, 10);
        var headerSize = ReadInt32(data, 14);
        if (headerSize is not (12 or 40 or 52 or 56 or 64 or 108 or 124))
        {
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        if (data.Length < 14 + headerSize)
        {
            error = DecodeError.Truncated;
            return false;
        }

        int width;
        int height;
        int planes;
        int bitsPerPixel;
        int compression = 0;
        int colorsUsed = 0;
        var paletteEntrySize = 4;
        uint redMask = 0, greenMask = 0, blueMask = 0, alphaMask = 0;

        if (headerSize == 12)
        {
            width = ReadUInt16(data, 18);
            height = ReadUInt16(data, 20);
            planes = ReadUInt16(data, 22);
            bitsPerPixel = ReadUInt16(data, 24);
            paletteEntrySize = 3;
        }
        else
        {
            width = ReadInt32(data, 18);
            height = ReadInt32(data, 22);
            planes = ReadUInt16(data, 26);
            bitsPerPixel = ReadUInt16(data, 28);
            compression = ReadInt32(data, 30);
            colorsUsed = ReadInt32(data, 46);

            if (headerSize >= 52)
            {
                redMask = (uint)ReadInt32(data, 54);
                greenMask = (uint)ReadInt32(data, 58);
                blueMask = (uint)ReadInt32(data, 62);
                if (headerSize >= 56) alphaMask = (uint)ReadInt32(data, 66);
            }
        }

        if (planes != 1) { error = DecodeError.InvalidData; return false; }
        if (width <= 0) { error = DecodeError.InvalidData; return false; }

        var topDown = height < 0;
        if (topDown) height = -height;
        if (height <= 0) { error = DecodeError.InvalidData; return false; }
        if (!ImageSizeLimits.IsValid(width, height)) { error = DecodeError.DimensionTooLarge; return false; }

        if (bitsPerPixel is not (1 or 4 or 8 or 16 or 24 or 32))
        {
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        if (compression is not (0 or 1 or 2 or 3))
        {
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        if (compression is 1 or 2 && bitsPerPixel is not (4 or 8))
        {
            error = DecodeError.InvalidData;
            return false;
        }

        if (compression == 3)
        {
            if (bitsPerPixel is not (16 or 32)) { error = DecodeError.InvalidData; return false; }
            if (redMask == 0)
            {
                // 位域掩码紧跟在 40 字节头之后
                var maskOffset = 14 + headerSize;
                if (maskOffset + 12 > data.Length) { error = DecodeError.Truncated; return false; }
                redMask = (uint)ReadInt32(data, maskOffset);
                greenMask = (uint)ReadInt32(data, maskOffset + 4);
                blueMask = (uint)ReadInt32(data, maskOffset + 8);
                if (maskOffset + 16 <= data.Length) alphaMask = (uint)ReadInt32(data, maskOffset + 12);
            }
        }

        if (bitsPerPixel == 16 && compression == 0)
        {
            redMask = 0x7C00;
            greenMask = 0x03E0;
            blueMask = 0x001F;
        }

        if (bitsPerPixel == 32 && compression == 0)
        {
            redMask = 0x00FF0000;
            greenMask = 0x0000FF00;
            blueMask = 0x000000FF;
            alphaMask = 0xFF000000;
        }

        var paletteOffset = 14 + headerSize;
        var declaredPaletteCount = colorsUsed > 0 ? colorsUsed : bitsPerPixel <= 8 ? 1 << bitsPerPixel : 0;
        // 调色板实际只占像素数据之前的空间；colorsUsed 为 0 时按可用空间裁剪（部分实现不写满默认表）。
        var availableEntries = declaredPaletteCount > 0 && pixelOffset > paletteOffset
            ? (pixelOffset - paletteOffset) / paletteEntrySize
            : 0;
        var paletteCount = Math.Min(declaredPaletteCount, Math.Max(0, availableEntries));

        header = new Header(width, height, bitsPerPixel, compression, pixelOffset, paletteOffset, paletteCount, paletteEntrySize, bitsPerPixel == 32 && alphaMask != 0, redMask, greenMask, blueMask, alphaMask, topDown);

        if (paletteCount > 0 && paletteOffset + paletteCount * paletteEntrySize > data.Length)
        {
            error = DecodeError.Truncated;
            return false;
        }

        if (pixelOffset < paletteOffset || pixelOffset > data.Length)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        return true;
    }

    private static bool DecodeUncompressed(ReadOnlySpan<byte> data, Header header, Span<byte> destination, int stride, out DecodeError error)
    {
        error = DecodeError.None;
        var width = header.Width;
        var height = header.Height;
        var bpp = header.BitsPerPixel;
        var rowBytes = (width * bpp + 31) / 32 * 4;

        if (header.PixelOffset + (long)rowBytes * height > data.Length)
        {
            error = DecodeError.Truncated;
            return false;
        }

        // 常见形态按行展开：24 位与 32 位（未压缩、标准掩码）不走逐像素分派
        if (bpp == 24)
        {
            for (var y = 0; y < height; y++)
            {
                var sourceRow = header.TopDown ? y : height - 1 - y;
                var source = data.Slice(header.PixelOffset + sourceRow * rowBytes);
                var row = destination.Slice(y * stride, width * 4);
                PixelOps.Rgb24ToRgba(source, width * 3, row, width * 4, width, 1, swapRedBlue: true);
            }

            return true;
        }

        if (bpp == 32 && header.Compression == 0 && header.RedMask == 0x00FF0000 && header.GreenMask == 0x0000FF00 && header.BlueMask == 0x000000FF)
        {
            for (var y = 0; y < height; y++)
            {
                var sourceRow = header.TopDown ? y : height - 1 - y;
                var source = data.Slice(header.PixelOffset + sourceRow * rowBytes);
                var row = destination.Slice(y * stride, width * 4);
                var sourceOffset = 0;
                var targetOffset = 0;
                for (var x = 0; x < width; x++)
                {
                    row[targetOffset] = source[sourceOffset + 2];
                    row[targetOffset + 1] = source[sourceOffset + 1];
                    row[targetOffset + 2] = source[sourceOffset];
                    var alpha = source[sourceOffset + 3];
                    row[targetOffset + 3] = alpha == 0 ? (byte)255 : alpha;
                    sourceOffset += 4;
                    targetOffset += 4;
                }
            }

            return true;
        }

        for (var y = 0; y < height; y++)
        {
            var sourceRow = header.TopDown ? y : height - 1 - y;
            var source = data.Slice(header.PixelOffset + sourceRow * rowBytes);
            var row = destination.Slice(y * stride, width * 4);

            for (var x = 0; x < width; x++)
            {
                switch (bpp)
                {
                    case 1:
                    case 4:
                    case 8:
                    {
                        var index = bpp switch
                        {
                            1 => (source[x >> 3] >> (7 - (x & 7))) & 1,
                            4 => (source[x >> 1] >> (((x & 1) == 0) ? 4 : 0)) & 0x0F,
                            _ => source[x],
                        };
                        WritePaletteColor(data, header, index, row, x);
                        break;
                    }

                    case 16:
                    case 32:
                    {
                        var value = bpp == 16 ? (uint)(source[x * 2] | source[x * 2 + 1] << 8) : ReadUInt32(source, x * 4);
                        row[x * 4] = Extract(value, header.RedMask);
                        row[x * 4 + 1] = Extract(value, header.GreenMask);
                        row[x * 4 + 2] = Extract(value, header.BlueMask);
                        var alpha = header.AlphaMask != 0 ? Extract(value, header.AlphaMask) : (byte)255;
                        row[x * 4 + 3] = bpp == 32 && header.Compression == 0 && alpha == 0 ? (byte)255 : alpha;
                        break;
                    }

                    case 24:
                        row[x * 4] = source[x * 3 + 2];
                        row[x * 4 + 1] = source[x * 3 + 1];
                        row[x * 4 + 2] = source[x * 3];
                        row[x * 4 + 3] = 255;
                        break;
                }
            }
        }

        return true;
    }

    private static void WritePaletteColor(ReadOnlySpan<byte> data, Header header, int index, Span<byte> row, int x)
    {
        if (index < header.PaletteCount)
        {
            var offset = header.PaletteOffset + index * header.PaletteEntrySize;
            row[x * 4] = data[offset + 2];
            row[x * 4 + 1] = data[offset + 1];
            row[x * 4 + 2] = data[offset];
            row[x * 4 + 3] = 255;
        }
        else
        {
            row[x * 4] = 0;
            row[x * 4 + 1] = 0;
            row[x * 4 + 2] = 0;
            row[x * 4 + 3] = 255;
        }
    }

    private static bool DecodeRle8(ReadOnlySpan<byte> data, Header header, Span<byte> destination, int stride, out DecodeError error)
    {
        error = DecodeError.None;
        // RLE 可在位图结束码处提前结束，也可用增量码跳过块：先清零目标，
        // 保证未覆盖像素是确定值（否则 DecodeAllocate 的未初始化数组泄露堆残留，P0-B01）。
        destination[..(stride * header.Height)].Clear();
        var position = header.PixelOffset;
        var x = 0;
        var y = header.TopDown ? 0 : header.Height - 1;

        // 只按数据长度推进：行写满或 y 越界后继续扫描，直到消费「位图结束」转义码（00 01）。
        while (position + 1 < data.Length)
        {
            var count = data[position++];
            var value = data[position++];

            if (count > 0)
            {
                if (y >= 0 && y < header.Height)
                {
                    for (var i = 0; i < count && x < header.Width; i++)
                    {
                        WritePaletteColor(data, header, value, destination.Slice(y * stride, header.Width * 4), x++);
                    }
                }

                continue;
            }

            // 转义码
            switch (value)
            {
                case 0: // 行结束
                    x = 0;
                    y += header.TopDown ? 1 : -1;
                    break;

                case 1: // 位图结束
                    return true;

                case 2: // 增量
                    if (position + 1 >= data.Length) { error = DecodeError.Truncated; return false; }
                    x += data[position++];
                    y += header.TopDown ? data[position++] : -data[position++];
                    break;

                default:
                {
                    var run = value;
                    if (position + run > data.Length) { error = DecodeError.Truncated; return false; }
                    if (y >= 0 && y < header.Height)
                    {
                        for (var i = 0; i < run && x < header.Width; i++)
                        {
                            WritePaletteColor(data, header, data[position + i], destination.Slice(y * stride, header.Width * 4), x++);
                        }
                    }

                    position += run;
                    if ((run & 1) != 0 && position < data.Length) position++; // 绝对模式按 2 字节对齐
                    break;
                }
            }
        }

        // 规范要求以「位图结束」转义码（00 01）收尾；数据耗尽而未遇结束码属截断。
        error = DecodeError.Truncated;
        return false;
    }

    private static bool DecodeRle4(ReadOnlySpan<byte> data, Header header, Span<byte> destination, int stride, out DecodeError error)
    {
        error = DecodeError.None;
        // 同 DecodeRle8：提前结束或跳过块时，未覆盖像素必须是确定值。
        destination[..(stride * header.Height)].Clear();
        var position = header.PixelOffset;
        var x = 0;
        var y = header.TopDown ? 0 : header.Height - 1;

        // 同 RLE8：按数据推进直到消费「位图结束」转义码；y 越界只停止写像素。
        while (position + 1 < data.Length)
        {
            var count = data[position++];
            var value = data[position++];

            if (count > 0)
            {
                if (y >= 0 && y < header.Height)
                {
                    for (var i = 0; i < count && x < header.Width; i++)
                    {
                        var index = (i & 1) == 0 ? value >> 4 : value & 0x0F;
                        WritePaletteColor(data, header, index, destination.Slice(y * stride, header.Width * 4), x++);
                    }
                }

                continue;
            }

            switch (value)
            {
                case 0:
                    x = 0;
                    y += header.TopDown ? 1 : -1;
                    break;

                case 1:
                    return true;

                case 2:
                    if (position + 1 >= data.Length) { error = DecodeError.Truncated; return false; }
                    x += data[position++];
                    y += header.TopDown ? data[position++] : -data[position++];
                    break;

                default:
                {
                    var nibbles = value;
                    var bytes = (nibbles + 1) / 2;
                    if (position + bytes > data.Length) { error = DecodeError.Truncated; return false; }
                    if (y >= 0 && y < header.Height)
                    {
                        for (var i = 0; i < nibbles && x < header.Width; i++)
                        {
                            var packed = data[position + i / 2];
                            var index = (i & 1) == 0 ? packed >> 4 : packed & 0x0F;
                            WritePaletteColor(data, header, index, destination.Slice(y * stride, header.Width * 4), x++);
                        }
                    }

                    position += bytes;
                    if ((bytes & 1) != 0 && position < data.Length) position++;
                    break;
                }
            }
        }

        // 同 RLE8：未遇「位图结束」转义码即截断。
        error = DecodeError.Truncated;
        return false;
    }

    private static byte Extract(uint value, uint mask)
    {
        if (mask == 0) return 0;
        var shift = System.Numerics.BitOperations.TrailingZeroCount(mask);
        var bits = System.Numerics.BitOperations.PopCount(mask);
        var raw = (value & mask) >> shift;
        return bits switch
        {
            5 => (byte)((raw * 255 + 15) / 31),
            6 => (byte)((raw * 255 + 31) / 63),
            8 => (byte)raw,
            _ => (byte)(raw >> Math.Max(0, bits - 8)),
        };
    }

    private static int ReadInt32(ReadOnlySpan<byte> data, int offset) =>
        data[offset] | data[offset + 1] << 8 | data[offset + 2] << 16 | data[offset + 3] << 24;

    private static int ReadUInt16(ReadOnlySpan<byte> data, int offset) => data[offset] | data[offset + 1] << 8;

    private static uint ReadUInt32(ReadOnlySpan<byte> data, int offset) =>
        (uint)(data[offset] | data[offset + 1] << 8 | data[offset + 2] << 16 | data[offset + 3] << 24);

    private static void WriteInt32(Span<byte> data, int offset, int value)
    {
        data[offset] = (byte)value;
        data[offset + 1] = (byte)(value >> 8);
        data[offset + 2] = (byte)(value >> 16);
        data[offset + 3] = (byte)(value >> 24);
    }

    private static void WriteInt16(Span<byte> data, int offset, short value)
    {
        data[offset] = (byte)value;
        data[offset + 1] = (byte)(value >> 8);
    }
}
