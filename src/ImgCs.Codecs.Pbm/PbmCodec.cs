// Netpbm 编解码（P1 至 P6）：位图、灰度、RGB；ASCII 与二进制；16 位按 FR-D-08 归一化。
namespace ImgCs.Codecs.Pbm;

internal static class PbmCodec
{
    private enum Kind
    {
        BitmapAscii,
        GrayAscii,
        RgbAscii,
        BitmapBinary,
        GrayBinary,
        RgbBinary,
    }

    public static bool TryReadInfo(ReadOnlySpan<byte> data, out ImageInfo info, out DecodeError error)
    {
        info = default;
        if (!TryParseHeader(data, out var kind, out var width, out var height, out var maxValue, out _, out error)) return false;

        info = new ImageInfo(
            ImageFormat.Pbm,
            width,
            height,
            bitsPerChannel: (byte)(maxValue > 255 ? 16 : kind is Kind.BitmapAscii or Kind.BitmapBinary ? 1 : 8),
            hasAlpha: false,
            isInterlaced: false);
        return true;
    }

    public static bool TryDecodeInto(ReadOnlySpan<byte> data, Span<byte> destination, int stride, out ImageInfo info, out DecodeError error)
    {
        info = default;
        if (!TryParseHeader(data, out var kind, out var width, out var height, out var maxValue, out var dataOffset, out error)) return false;

        info = new ImageInfo(
            ImageFormat.Pbm,
            width,
            height,
            bitsPerChannel: (byte)(maxValue > 255 ? 16 : kind is Kind.BitmapAscii or Kind.BitmapBinary ? 1 : 8),
            hasAlpha: false,
            isInterlaced: false);

        var required = (long)stride * (height - 1) + width * 4L;
        if (stride < width * 4 || destination.Length < required)
        {
            error = DecodeError.DestinationTooSmall;
            return false;
        }

        return kind switch
        {
            Kind.BitmapAscii => DecodeBitmapAscii(data, dataOffset, width, height, destination, stride, out error),
            Kind.GrayAscii => DecodeGrayAscii(data, dataOffset, width, height, maxValue, destination, stride, out error),
            Kind.RgbAscii => DecodeRgbAscii(data, dataOffset, width, height, maxValue, destination, stride, out error),
            Kind.BitmapBinary => DecodeBitmapBinary(data, dataOffset, width, height, destination, stride, out error),
            Kind.GrayBinary => DecodeGrayBinary(data, dataOffset, width, height, maxValue, destination, stride, out error),
            _ => DecodeRgbBinary(data, dataOffset, width, height, maxValue, destination, stride, out error),
        };
    }

    public static int GetMaxEncodedSize(int width, int height) => 64 + width * height * 4 * 3 + height;

    public static bool TryEncode(ReadOnlySpan<byte> rgba, int width, int height, int sourceStride, PbmEncodeOptions options, Span<byte> destination, out int bytesWritten, out EncodeError error)
    {
        bytesWritten = 0;
        error = EncodeError.None;

        var gray = true;
        for (var y = 0; y < height && gray; y++)
        {
            var row = rgba.Slice(y * sourceStride, width * 4);
            for (var x = 0; x < width; x++)
            {
                if (row[x * 4] != row[x * 4 + 1] || row[x * 4] != row[x * 4 + 2]) gray = false;
                if (row[x * 4 + 3] != 255) { error = EncodeError.UnsupportedFeature; return false; }
                if (!gray) break;
            }
        }

        var bound = GetMaxEncodedSize(width, height);
        var rented = ImgCs.Core.Memory.BufferPool.Rent(bound);
        try
        {
            var position = 0;
            if (options.Ascii)
            {
                var magic = gray ? "P2"u8 : "P3"u8;
                magic.CopyTo(rented);
                position += 2;
                position += WriteAscii(rented.AsSpan(position), $"\n{width} {height}\n255\n");
                for (var y = 0; y < height; y++)
                {
                    var row = rgba.Slice(y * sourceStride, width * 4);
                    for (var x = 0; x < width; x++)
                    {
                        if (gray)
                        {
                            position += WriteAscii(rented.AsSpan(position), $"{row[x * 4]} ");
                        }
                        else
                        {
                            position += WriteAscii(rented.AsSpan(position), $"{row[x * 4]} {row[x * 4 + 1]} {row[x * 4 + 2]} ");
                        }
                    }

                    rented[position++] = (byte)'\n';
                }
            }
            else
            {
                var magic = gray ? "P5"u8 : "P6"u8;
                magic.CopyTo(rented);
                position += 2;
                position += WriteAscii(rented.AsSpan(position), $"\n{width} {height}\n255\n");
                for (var y = 0; y < height; y++)
                {
                    var row = rgba.Slice(y * sourceStride, width * 4);
                    for (var x = 0; x < width; x++)
                    {
                        rented[position++] = row[x * 4];
                        if (!gray)
                        {
                            rented[position++] = row[x * 4 + 1];
                            rented[position++] = row[x * 4 + 2];
                        }
                    }
                }
            }

            if (destination.Length < position)
            {
                bytesWritten = position;
                error = EncodeError.BufferTooSmall;
                return false;
            }

            rented.AsSpan(0, position).CopyTo(destination);
            bytesWritten = position;
            return true;
        }
        finally
        {
            ImgCs.Core.Memory.BufferPool.Return(rented);
        }
    }

    private static int WriteAscii(Span<byte> destination, string text)
    {
        for (var i = 0; i < text.Length; i++) destination[i] = (byte)text[i];
        return text.Length;
    }

    private static bool TryParseHeader(ReadOnlySpan<byte> data, out Kind kind, out int width, out int height, out int maxValue, out int dataOffset, out DecodeError error)
    {
        kind = Kind.BitmapAscii;
        width = 0;
        height = 0;
        maxValue = 255;
        dataOffset = 0;
        error = DecodeError.None;

        if (data.Length < 3 || data[0] != (byte)'P' || data[1] < (byte)'1' || data[1] > (byte)'6')
        {
            error = DecodeError.InvalidSignature;
            return false;
        }

        kind = data[1] switch
        {
            (byte)'1' => Kind.BitmapAscii,
            (byte)'2' => Kind.GrayAscii,
            (byte)'3' => Kind.RgbAscii,
            (byte)'4' => Kind.BitmapBinary,
            (byte)'5' => Kind.GrayBinary,
            _ => Kind.RgbBinary,
        };

        var position = 2;
        if (!TryReadInt(data, ref position, out width, out error)) return false;
        if (!TryReadInt(data, ref position, out height, out error)) return false;
        if (kind is not (Kind.BitmapAscii or Kind.BitmapBinary))
        {
            if (!TryReadInt(data, ref position, out maxValue, out error)) return false;
            if (maxValue is <= 0 or > 65535) { error = DecodeError.InvalidData; return false; }
        }

        if (width <= 0 || height <= 0) { error = DecodeError.InvalidData; return false; }
        if (!ImageLimits.IsValid(width, height)) { error = DecodeError.DimensionTooLarge; return false; }

        // 二进制格式要求头部后恰好一个空白字节。
        if (position >= data.Length) { error = DecodeError.Truncated; return false; }
        if (kind is Kind.BitmapBinary or Kind.GrayBinary or Kind.RgbBinary)
        {
            if (data[position] == (byte)'\r' && position + 1 < data.Length && data[position + 1] == (byte)'\n') position += 2;
            else if (data[position] is (byte)' ' or (byte)'\t' or (byte)'\n' or (byte)'\r' or 0x0B or 0x0C) position++;
            else { error = DecodeError.InvalidData; return false; }
        }

        dataOffset = position;
        return true;
    }

    private static bool TryReadInt(ReadOnlySpan<byte> data, ref int position, out int value, out DecodeError error)
    {
        value = 0;
        error = DecodeError.None;

        // 跳过空白与注释
        while (position < data.Length)
        {
            var b = data[position];
            if (b is (byte)' ' or (byte)'\t' or (byte)'\n' or (byte)'\r' or 0x0B or 0x0C)
            {
                position++;
                continue;
            }

            if (b == (byte)'#')
            {
                while (position < data.Length && data[position] is not (byte)'\n') position++;
                continue;
            }

            break;
        }

        var start = position;
        while (position < data.Length && data[position] is >= (byte)'0' and <= (byte)'9')
        {
            if (value > int.MaxValue / 10) { error = DecodeError.InvalidData; return false; }
            value = value * 10 + (data[position] - '0');
            position++;
        }

        if (position == start) { error = data.Length <= start ? DecodeError.Truncated : DecodeError.InvalidData; return false; }
        return true;
    }

    private static bool DecodeBitmapAscii(ReadOnlySpan<byte> data, int offset, int width, int height, Span<byte> destination, int stride, out DecodeError error)
    {
        var position = offset;
        for (var y = 0; y < height; y++)
        {
            var row = destination.Slice(y * stride, width * 4);
            for (var x = 0; x < width; x++)
            {
                if (!TryReadIntInRange(data, ref position, 0, 1, out var bit, out error)) return false;
                var value = bit == 1 ? (byte)0 : (byte)255;
                row[x * 4] = value;
                row[x * 4 + 1] = value;
                row[x * 4 + 2] = value;
                row[x * 4 + 3] = 255;
            }
        }

        error = DecodeError.None;
        return true;
    }

    private static bool DecodeGrayAscii(ReadOnlySpan<byte> data, int offset, int width, int height, int maxValue, Span<byte> destination, int stride, out DecodeError error)
    {
        var position = offset;
        for (var y = 0; y < height; y++)
        {
            var row = destination.Slice(y * stride, width * 4);
            for (var x = 0; x < width; x++)
            {
                if (!TryReadIntInRange(data, ref position, 0, maxValue, out var sample, out error)) return false;
                var value = ScaleToByte(sample, maxValue);
                row[x * 4] = value;
                row[x * 4 + 1] = value;
                row[x * 4 + 2] = value;
                row[x * 4 + 3] = 255;
            }
        }

        error = DecodeError.None;
        return true;
    }

    private static bool DecodeRgbAscii(ReadOnlySpan<byte> data, int offset, int width, int height, int maxValue, Span<byte> destination, int stride, out DecodeError error)
    {
        var position = offset;
        for (var y = 0; y < height; y++)
        {
            var row = destination.Slice(y * stride, width * 4);
            for (var x = 0; x < width; x++)
            {
                if (!TryReadIntInRange(data, ref position, 0, maxValue, out var r, out error)) return false;
                if (!TryReadIntInRange(data, ref position, 0, maxValue, out var g, out error)) return false;
                if (!TryReadIntInRange(data, ref position, 0, maxValue, out var b, out error)) return false;
                row[x * 4] = ScaleToByte(r, maxValue);
                row[x * 4 + 1] = ScaleToByte(g, maxValue);
                row[x * 4 + 2] = ScaleToByte(b, maxValue);
                row[x * 4 + 3] = 255;
            }
        }

        error = DecodeError.None;
        return true;
    }

    private static bool DecodeBitmapBinary(ReadOnlySpan<byte> data, int offset, int width, int height, Span<byte> destination, int stride, out DecodeError error)
    {
        error = DecodeError.None;
        var rowBytes = (width + 7) / 8;
        if (offset + (long)rowBytes * height > data.Length) { error = DecodeError.Truncated; return false; }

        for (var y = 0; y < height; y++)
        {
            var row = destination.Slice(y * stride, width * 4);
            for (var x = 0; x < width; x++)
            {
                var bit = (data[offset + y * rowBytes + (x >> 3)] >> (7 - (x & 7))) & 1;
                var value = bit == 1 ? (byte)0 : (byte)255;
                row[x * 4] = value;
                row[x * 4 + 1] = value;
                row[x * 4 + 2] = value;
                row[x * 4 + 3] = 255;
            }
        }

        return true;
    }

    private static bool DecodeGrayBinary(ReadOnlySpan<byte> data, int offset, int width, int height, int maxValue, Span<byte> destination, int stride, out DecodeError error)
    {
        error = DecodeError.None;
        var bytesPerSample = maxValue > 255 ? 2 : 1;
        if (offset + (long)width * height * bytesPerSample > data.Length) { error = DecodeError.Truncated; return false; }

        for (var y = 0; y < height; y++)
        {
            var row = destination.Slice(y * stride, width * 4);
            for (var x = 0; x < width; x++)
            {
                var index = offset + (y * width + x) * bytesPerSample;
                var sample = bytesPerSample == 1 ? data[index] : (data[index] << 8) | data[index + 1];
                var value = ScaleToByte(sample, maxValue);
                row[x * 4] = value;
                row[x * 4 + 1] = value;
                row[x * 4 + 2] = value;
                row[x * 4 + 3] = 255;
            }
        }

        return true;
    }

    private static bool DecodeRgbBinary(ReadOnlySpan<byte> data, int offset, int width, int height, int maxValue, Span<byte> destination, int stride, out DecodeError error)
    {
        error = DecodeError.None;
        var bytesPerSample = maxValue > 255 ? 2 : 1;
        if (offset + (long)width * height * 3 * bytesPerSample > data.Length) { error = DecodeError.Truncated; return false; }

        for (var y = 0; y < height; y++)
        {
            var row = destination.Slice(y * stride, width * 4);
            for (var x = 0; x < width; x++)
            {
                var index = offset + (y * width + x) * 3 * bytesPerSample;
                for (var c = 0; c < 3; c++)
                {
                    var sample = bytesPerSample == 1
                        ? data[index + c]
                        : (data[index + c * 2] << 8) | data[index + c * 2 + 1];
                    row[x * 4 + c] = ScaleToByte(sample, maxValue);
                }

                row[x * 4 + 3] = 255;
            }
        }

        return true;
    }

    private static byte ScaleToByte(int sample, int maxValue) =>
        maxValue == 255 ? (byte)sample : (byte)((sample * 255 + maxValue / 2) / maxValue);

    private static bool TryReadIntInRange(ReadOnlySpan<byte> data, ref int position, int min, int max, out int value, out DecodeError error)
    {
        if (!TryReadInt(data, ref position, out value, out error)) return false;
        if (value < min || value > max) { error = DecodeError.InvalidData; return false; }
        return true;
    }
}
