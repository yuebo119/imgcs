// TGA 编解码（Truevision TGA）：类型 1/2/3/9/10/11，灰度/调色板/真彩，RLE；类型 32/33（Huffman/Delta）显式不支持。
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using ImgCs.Core;
using ImgCs.Core.Pixels;

namespace ImgCs.Codecs.Tga;

internal static class TgaCodec
{
    /// <summary>24 位 BGR(A) 源到 RGBA 目标的跨 lane 字节置换（一次 8 像素，含 alpha 位留 0）。</summary>
    private static readonly Vector256<byte> CrossLaneBgraToRgba = Vector256.Create<byte>(
        [2, 1, 0, 0, 5, 4, 3, 0, 8, 7, 6, 0, 11, 10, 9, 0,
         14, 13, 12, 0, 17, 16, 15, 0, 20, 19, 18, 0, 23, 22, 21, 0]);

    /// <summary>补 alpha=255 的按位置掩码。</summary>
    private static readonly Vector256<byte> AlphaBytes256 = Vector256.Create(0xFF000000u).AsByte();

    public static bool TryDecode(in DecodeRequest request, out DecodeResult result)
    {
        if (!TryParseHeader(request.Input, out var header, out var error))
        {
            result = DecodeResult.Failure(error);
            return false;
        }

        var info = new ImageInfo(ImageFormat.Tga, header.Width, header.Height, 8, header.HasAlpha, isInterlaced: false);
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

        var decoded = Decode(request.Input, header, destination.Pixels, destination.Stride, out error);
        result = decoded ? new DecodeResult(info, DecodeError.None, allocatedRgba) : DecodeResult.Failure(error);
        return decoded;
    }

    public static int GetMaxEncodedSize(int width, int height) => 18 + width * height * 5 + height * 6 + 1024;

    public static bool TryEncode(in EncodeRequest<TgaEncodeOptions> request, out EncodeResult result)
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

    private static bool EncodeCore(in EncodeRequest<TgaEncodeOptions> request, out int bytesWritten, out EncodeError error)
    {
        bytesWritten = 0;
        error = EncodeError.None;
        var rgba = request.Source.Pixels;
        var width = request.Source.Width;
        var height = request.Source.Height;
        var sourceStride = request.Source.Stride;
        var options = request.Options;
        var destination = request.Destination;

        var hasAlpha = PixelOps.HasAlpha(rgba, sourceStride, width, height);

        var bpp = hasAlpha ? 32 : 24;
        var headerSize = 18;
        if (destination.Length < headerSize)
        {
            error = EncodeError.DestinationTooSmall;
            bytesWritten = RequiredBytes(rgba, width, height, sourceStride, options.UseRle, bpp);
            return false;
        }

        // 头 18 字节必须全写：字节 3..11（颜色表规格、原点等保留字段）也要落笔，
        // 否则复用调用方缓冲时产物会带旧内容（NFR-06 确定性）。
        destination[..headerSize].Clear();
        destination[2] = options.UseRle ? (byte)10 : (byte)2;
        destination[12] = (byte)width;
        destination[13] = (byte)(width >> 8);
        destination[14] = (byte)height;
        destination[15] = (byte)(height >> 8);
        destination[16] = (byte)bpp;
        destination[17] = (byte)(0x20 | (bpp == 32 ? 8 : 0)); // 顶行优先 + 属性位

        var position = headerSize;

        // 非 RLE 主路径保持精简（每行一次 PixelOps 调用），RLE 逻辑单独成方法：
        // 两条路径共用 TryEncode 会让后者超过 JIT 内联预算，连带拖慢非 RLE 路径
        if (!options.UseRle)
        {
            for (var y = 0; y < height; y++)
            {
                var row = rgba.Slice(y * sourceStride, width * 4);
                var rowBytes = width * (bpp / 8);
                if (position + rowBytes > destination.Length) return TooSmall(RequiredBytes(rgba, width, height, sourceStride, useRle: false, bpp), out bytesWritten, out error);
                if (bpp == 24) PixelOps.RgbaToBgr(row, width * 4, destination[position..], rowBytes, width, 1);
                else PixelOps.RgbaToBgra(row, width * 4, destination[position..], rowBytes, width, 1);
                position += rowBytes;
            }

            bytesWritten = position;
            return true;
        }

        return EncodeRle(rgba, width, height, sourceStride, bpp, destination, headerSize, out bytesWritten, out error);
    }

    private static bool EncodeRle(
        ReadOnlySpan<byte> rgba,
        int width,
        int height,
        int sourceStride,
        int bpp,
        Span<byte> destination,
        int headerSize,
        out int bytesWritten,
        out EncodeError error)
    {
        error = EncodeError.None;
        var position = headerSize;
        var pixelBytes = bpp / 8;

        for (var y = 0; y < height; y++)
        {
            var row = rgba.Slice(y * sourceStride, width * 4);
            var x = 0;
            while (x < width)
            {
                // 统计同像素游程（最多 128）
                var run = 1;
                while (x + run < width && run < 128 && SamePixel(row, x, x + run)) run++;

                if (run >= 2)
                {
                    if (position + 1 + pixelBytes > destination.Length) return TooSmall(RequiredBytes(rgba, width, height, sourceStride, useRle: true, bpp), out bytesWritten, out error);
                    destination[position++] = (byte)(0x80 | (run - 1));
                    position = WritePixel(destination, position, row, x, bpp, ref error);
                    if (error != EncodeError.None) return TooSmall(RequiredBytes(rgba, width, height, sourceStride, useRle: true, bpp), out bytesWritten, out error);
                    x += run;
                }
                else
                {
                    // 原始包：连续不同像素（最多 128）
                    var raw = 1;
                    while (x + raw < width && raw < 128 && !SamePixel(row, x + raw - 1, x + raw)) raw++;
                    if (position + 1 + raw * pixelBytes > destination.Length) return TooSmall(RequiredBytes(rgba, width, height, sourceStride, useRle: true, bpp), out bytesWritten, out error);
                    destination[position++] = (byte)(raw - 1);
                    for (var i = 0; i < raw; i++)
                    {
                        position = WritePixel(destination, position, row, x + i, bpp, ref error);
                        if (error != EncodeError.None) return TooSmall(RequiredBytes(rgba, width, height, sourceStride, useRle: true, bpp), out bytesWritten, out error);
                    }

                    x += raw;
                }
            }
        }

        bytesWritten = position;
        return true;
    }

    /// <summary>
    /// 实际所需字节数（S-9）：非 RLE 为精确长度，RLE 用与 EncodeRle 同一游程扫描只累计长度。
    /// 回填值可直接用于两段式扩容重试，不再回填上界。
    /// </summary>
    private static int RequiredBytes(
        ReadOnlySpan<byte> rgba,
        int width,
        int height,
        int sourceStride,
        bool useRle,
        int bpp)
    {
        const int headerSize = 18;
        if (!useRle)
        {
            return headerSize + (width * height * (bpp / 8));
        }

        return headerSize + MeasureRlePayload(rgba, width, height, sourceStride, bpp);
    }

    /// <summary>与 <see cref="EncodeRle"/> 完全同形的游程扫描，只累计输出长度。</summary>
    private static int MeasureRlePayload(ReadOnlySpan<byte> rgba, int width, int height, int sourceStride, int bpp)
    {
        var length = 0;
        var pixelBytes = bpp / 8;
        for (var y = 0; y < height; y++)
        {
            var row = rgba.Slice(y * sourceStride, width * 4);
            var x = 0;
            while (x < width)
            {
                var run = 1;
                while (x + run < width && run < 128 && SamePixel(row, x, x + run)) run++;

                if (run >= 2)
                {
                    length += 1 + pixelBytes;
                    x += run;
                }
                else
                {
                    var raw = 1;
                    while (x + raw < width && raw < 128 && !SamePixel(row, x + raw - 1, x + raw)) raw++;
                    length += 1 + (raw * pixelBytes);
                    x += raw;
                }
            }
        }

        return length;
    }

    private static bool TooSmall(int required, out int backfilled, out EncodeError error)
    {
        // FR-E-04：容量不足时必须回填所需字节数，供两段式调用直接扩容重试。
        // 中途失败时实际产物未知，回填同一上界（与头部不足路径一致）。
        backfilled = required;
        error = EncodeError.DestinationTooSmall;
        return false;
    }

    private static int WritePixel(Span<byte> destination, int position, ReadOnlySpan<byte> row, int x, int bpp, ref EncodeError error)
    {
        var value = System.Runtime.CompilerServices.Unsafe.ReadUnaligned<uint>(
            ref System.Runtime.CompilerServices.Unsafe.Add(
                ref System.Runtime.InteropServices.MemoryMarshal.GetReference(row), x * 4));
        // RGBA → BGRA/BGR：只交换 R 与 B 两个字节
        var swapped = (value & 0xFF00FF00u) | ((value & 0x00FF0000u) >> 16) | ((value & 0x000000FFu) << 16);

        if (bpp == 32)
        {
            if (position + 4 > destination.Length) { error = EncodeError.DestinationTooSmall; return position; }
            System.Runtime.CompilerServices.Unsafe.WriteUnaligned(ref destination[position], swapped);
            return position + 4;
        }

        // 24 位：有余量时写满 4 字节（多出的属性字节会被下一像素覆盖），否则退回 3 字节
        if (position + 4 <= destination.Length)
        {
            System.Runtime.CompilerServices.Unsafe.WriteUnaligned(ref destination[position], swapped);
            return position + 3;
        }

        if (position + 3 > destination.Length) { error = EncodeError.DestinationTooSmall; return position; }
        destination[position] = (byte)(value >> 16);
        destination[position + 1] = (byte)(value >> 8);
        destination[position + 2] = (byte)value;
        return position + 3;
    }

    private static bool SamePixel(ReadOnlySpan<byte> row, int a, int b) =>
        System.Runtime.CompilerServices.Unsafe.ReadUnaligned<uint>(
            ref System.Runtime.CompilerServices.Unsafe.Add(
                ref System.Runtime.InteropServices.MemoryMarshal.GetReference(row), a * 4))
        == System.Runtime.CompilerServices.Unsafe.ReadUnaligned<uint>(
            ref System.Runtime.CompilerServices.Unsafe.Add(
                ref System.Runtime.InteropServices.MemoryMarshal.GetReference(row), b * 4));

    private readonly struct Header
    {
        public readonly int ImageType;
        public readonly int ColorMapFirst;
        public readonly int ColorMapLength;
        public readonly int ColorMapEntryBits;
        public readonly int Width;
        public readonly int Height;
        public readonly int BitsPerPixel;
        public readonly int Descriptor;
        public readonly int IdLength;
        public readonly bool HasAlpha;

        public Header(int imageType, int colorMapFirst, int colorMapLength, int colorMapEntryBits, int width, int height, int bitsPerPixel, int descriptor, int idLength, bool hasAlpha)
        {
            ImageType = imageType;
            ColorMapFirst = colorMapFirst;
            ColorMapLength = colorMapLength;
            ColorMapEntryBits = colorMapEntryBits;
            Width = width;
            Height = height;
            BitsPerPixel = bitsPerPixel;
            Descriptor = descriptor;
            IdLength = idLength;
            HasAlpha = hasAlpha;
        }
    }

    private static bool TryParseHeader(ReadOnlySpan<byte> data, out Header header, out DecodeError error)
    {
        header = default;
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
        if (!ImageSizeLimits.IsValid(width, height)) { error = DecodeError.DimensionTooLarge; return false; }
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

        var attributeBits = descriptor & 0x0F;
        header = new Header(imageType, data[3] | data[4] << 8, data[5] | data[6] << 8, data[7], width, height, bitsPerPixel, descriptor, data[0], attributeBits > 0 || bitsPerPixel == 32);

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
            if (header.ColorMapEntryBits is not (15 or 16 or 24 or 32))
            {
                error = DecodeError.InvalidData;
                return false;
            }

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

        // 常见形态：24/32 位真彩、RLE——按段整段写，避免逐像素分派与写出。
        // 水平翻转会打乱段内像素顺序，仍走通用路径；上下翻转只改目标行号，代价每段一次。
        if (rle && header.ImageType == 10 && header.BitsPerPixel is 24 or 32 && !rightToLeft)
        {
            return DecodeTrueColorRle(data, header, destination, stride, position, topToBottom, out error);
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

    /// <summary>
    /// 24/32 位真彩 RLE 快路径：段按行拆开后整段写。
    /// 重复段用 <c>Span&lt;uint&gt;.Fill</c>，字面量段用 <see cref="PixelOps"/> 的向量转换。
    /// </summary>
    private static bool DecodeTrueColorRle(ReadOnlySpan<byte> data, Header header, Span<byte> destination, int stride, int position, bool topToBottom, out DecodeError error)
    {
        error = DecodeError.None;
        var pixelBytes = header.BitsPerPixel == 32 ? 4 : 3;
        var width = header.Width;
        var total = width * header.Height;
        var pixel = 0;
        var row = 0;
        var col = 0;

        while (pixel < total)
        {
            if (position >= data.Length) { error = DecodeError.Truncated; return false; }
            var packet = data[position++];
            var remaining = (packet & 0x7F) + 1;

            if ((packet & 0x80) != 0)
            {
                if (position + pixelBytes > data.Length) { error = DecodeError.Truncated; return false; }
                var alpha = pixelBytes == 4 ? data[position + 3] : (byte)255;
                // 目标为 RGBA，低字节放 R；源为 BGR(A)，故 R 取自 +2
                var pattern = (uint)(data[position + 2] | data[position + 1] << 8 | data[position] << 16 | alpha << 24);
                position += pixelBytes;

                while (remaining > 0 && pixel < total)
                {
                    var count = Math.Min(Math.Min(remaining, width - col), total - pixel);
                    var targetRow = topToBottom ? row : header.Height - 1 - row;
                    var offset = (targetRow * stride) + (col * 4);
                    if (count <= 4 && col + 4 <= width && pixel + 4 <= total)
                    {
                        // 一次写满 4 像素；count 之后的几个像素属于后续段，会被覆盖
                        var quad = Vector128.Create(pattern).AsByte();
                        quad.StoreUnsafe(ref MemoryMarshal.GetReference(destination), (nuint)offset);
                    }
                    else
                    {
                        MemoryMarshal.Cast<byte, uint>(destination.Slice(offset, count * 4)).Fill(pattern);
                    }
                    pixel += count;
                    remaining -= count;
                    col += count;
                    if (col == width) { col = 0; row++; }
                }
            }
            else
            {
                // 只读实际可容纳的像素数：末尾不完整段按截断像素静默结束，与通用路径一致
                var bytes = Math.Min(remaining, total - pixel) * pixelBytes;
                if (position + bytes > data.Length) { error = DecodeError.Truncated; return false; }
                var source = data.Slice(position, bytes);
                position += bytes;
                var sourceOffset = 0;

                while (remaining > 0 && pixel < total)
                {
                    var count = Math.Min(Math.Min(remaining, width - col), total - pixel);
                    var targetRow = topToBottom ? row : header.Height - 1 - row;
                    var target = destination.Slice((targetRow * stride) + (col * 4), count * 4);
                    if (pixelBytes == 3)
                    {
                        // 一次 8 像素（24 字节源 → 32 字节目标）；不足 11 像素时该宽度会越界读，走标量尾
                        var x = 0;
                        for (; x + 11 <= count; x += 8)
                        {
                            var raw = Vector256.LoadUnsafe(ref MemoryMarshal.GetReference(source), (nuint)(sourceOffset + x * 3));
                            var shuffled = Vector256.Shuffle(raw, CrossLaneBgraToRgba) | AlphaBytes256;
                            Vector256.StoreUnsafe(shuffled, ref MemoryMarshal.GetReference(target), (nuint)(x * 4));
                        }

                        for (; x < count; x++)
                        {
                            var o = x * 4;
                            var i = sourceOffset + x * 3;
                            target[o] = source[i + 2];
                            target[o + 1] = source[i + 1];
                            target[o + 2] = source[i];
                            target[o + 3] = 255;
                        }
                    }
                    else
                    {
                        // 源 BGRA 到目标 RGBA 的首末通道交换与 RGBA→BGRA 是同一操作
                        PixelOps.RgbaToBgra(source.Slice(sourceOffset, count * 4), count * 4, target, count * 4, count, 1);
                    }

                    sourceOffset += count * pixelBytes;
                    pixel += count;
                    remaining -= count;
                    col += count;
                    if (col == width) { col = 0; row++; }
                }
            }
        }

        return true;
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
