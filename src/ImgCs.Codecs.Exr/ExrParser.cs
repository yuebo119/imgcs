using System.Buffers.Binary;
using System.Text;

namespace ImgCs.Codecs.Exr;

/// <summary>EXR 头部解析：scanline、单部件、RGBA 通道；拒绝 tiled/deep/multipart。</summary>
internal static class ExrParser
{
    private const int MaxNameLength = 255;

    public static bool TryParse(ReadOnlySpan<byte> data, out ExrHeader header, out DecodeError error)
    {
        header = null!;

        if (data.Length < 8)
        {
            error = DecodeError.Truncated;
            return false;
        }

        if (BinaryPrimitives.ReadInt32LittleEndian(data) != ExrConstants.Magic)
        {
            error = DecodeError.InvalidSignature;
            return false;
        }

        var version = BinaryPrimitives.ReadInt32LittleEndian(data[4..]);
        if ((version & 0xFF) != ExrConstants.VersionNumber)
        {
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        if ((version & (ExrConstants.TiledFlag | ExrConstants.DeepFlag | ExrConstants.MultipartFlag)) != 0)
        {
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        var position = 8;
        var channels = new List<ExrChannel>();
        var compression = -1;
        var lineOrder = 0;
        var hasWindow = false;
        var xMin = 0;
        var yMin = 0;
        var xMax = 0;
        var yMax = 0;

        while (true)
        {
            if (!TryReadCString(data, ref position, out var name))
            {
                error = DecodeError.Truncated;
                return false;
            }

            if (name.Length == 0)
            {
                break;
            }

            if (!TryReadCString(data, ref position, out var type))
            {
                error = DecodeError.Truncated;
                return false;
            }

            if (position + 4 > data.Length)
            {
                error = DecodeError.Truncated;
                return false;
            }

            var size = BinaryPrimitives.ReadInt32LittleEndian(data[position..]);
            position += 4;
            // position + size 的 int 加法在 size 接近 int.MaxValue 时回绕为负，绕过长度检查后
            // Slice 负数索引抛异常（P0-A11）。改为与剩余长度直接比较。
            if (size < 0 || size > data.Length - position)
            {
                error = DecodeError.Truncated;
                return false;
            }

            var value = data.Slice(position, size);
            position += size;

            switch (name)
            {
                case "channels":
                    if (type != "chlist")
                    {
                        error = DecodeError.InvalidData;
                        return false;
                    }

                    if (!TryParseChannels(value, channels, out error))
                    {
                        return false;
                    }

                    break;

                case "compression":
                    if (type != "compression" || size < 1)
                    {
                        error = DecodeError.InvalidData;
                        return false;
                    }

                    compression = value[0];
                    break;

                case "dataWindow":
                    if (type != "box2i" || size < 16)
                    {
                        error = DecodeError.InvalidData;
                        return false;
                    }

                    xMin = BinaryPrimitives.ReadInt32LittleEndian(value);
                    yMin = BinaryPrimitives.ReadInt32LittleEndian(value[4..]);
                    xMax = BinaryPrimitives.ReadInt32LittleEndian(value[8..]);
                    yMax = BinaryPrimitives.ReadInt32LittleEndian(value[12..]);
                    hasWindow = true;
                    break;

                case "lineOrder":
                    if (type != "lineOrder" || size < 1)
                    {
                        error = DecodeError.InvalidData;
                        return false;
                    }

                    lineOrder = value[0];
                    break;
            }
        }

        if (channels.Count == 0 || compression < 0 || !hasWindow)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        if (compression is not (ExrConstants.CompressionNone or ExrConstants.CompressionRle or
            ExrConstants.CompressionZips or ExrConstants.CompressionZip))
        {
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        if (lineOrder > 1)
        {
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        if (xMax < xMin || yMax < yMin)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        var width = (long)xMax - xMin + 1;
        var height = (long)yMax - yMin + 1;
        if (width <= 0 || height <= 0 || width > int.MaxValue || height > int.MaxValue)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        var rIndex = FindChannel(channels, "R");
        var gIndex = FindChannel(channels, "G");
        var bIndex = FindChannel(channels, "B");
        var aIndex = FindChannel(channels, "A");
        if (rIndex < 0 || gIndex < 0 || bIndex < 0)
        {
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        var bitsPerChannel = 16;
        foreach (var channel in channels)
        {
            if (channel.PixelType != ExrConstants.PixelTypeHalf)
            {
                bitsPerChannel = 32;
            }
        }

        var blockHeight = compression == ExrConstants.CompressionZip ? 16 : 1;
        var blockCount = ((int)height + blockHeight - 1) / blockHeight;
        var tableLength = (long)blockCount * 8;
        if (position + tableLength > data.Length)
        {
            error = DecodeError.Truncated;
            return false;
        }

        var offsets = new long[blockCount];
        for (var i = 0; i < blockCount; i++)
        {
            var offset = BinaryPrimitives.ReadInt64LittleEndian(data[(position + i * 8)..]);
            // offset + 8 的 long 加法在 offset 接近 long.MaxValue 时回绕为负（P0-A12）。
            if (offset < position + tableLength)
            {
                error = DecodeError.InvalidData; // 偏移指回表内，结构非法
                return false;
            }

            // 偏移超出已读数据属长度不足（S-14），不是结构非法。
            if (offset > (long)data.Length - 8)
            {
                error = DecodeError.Truncated;
                return false;
            }

            offsets[i] = offset;
        }

        header = new ExrHeader(
            (int)width,
            (int)height,
            xMin,
            yMin,
            xMax,
            yMax,
            compression,
            lineOrder,
            channels.ToArray(),
            rIndex,
            gIndex,
            bIndex,
            aIndex,
            bitsPerChannel,
            blockHeight,
            offsets,
            position);
        error = DecodeError.None;
        return true;
    }

    private static bool TryParseChannels(ReadOnlySpan<byte> value, List<ExrChannel> channels, out DecodeError error)
    {
        var position = 0;
        while (position < value.Length)
        {
            if (!TryReadCString(value, ref position, out var name))
            {
                error = DecodeError.InvalidData;
                return false;
            }

            if (name.Length == 0)
            {
                break;
            }

            if (position + 16 > value.Length)
            {
                error = DecodeError.Truncated;
                return false;
            }

            var pixelType = BinaryPrimitives.ReadInt32LittleEndian(value[position..]);
            position += 4;
            position += 4; // pLinear + reserved
            var xSampling = BinaryPrimitives.ReadInt32LittleEndian(value[position..]);
            var ySampling = BinaryPrimitives.ReadInt32LittleEndian(value[(position + 4)..]);
            position += 8;

            if (pixelType is not (ExrConstants.PixelTypeUint or ExrConstants.PixelTypeHalf or ExrConstants.PixelTypeFloat))
            {
                error = DecodeError.UnsupportedFeature;
                return false;
            }

            if (xSampling != 1 || ySampling != 1)
            {
                error = DecodeError.UnsupportedFeature;
                return false;
            }

            foreach (var existing in channels)
            {
                if (existing.Name == name)
                {
                    error = DecodeError.InvalidData;
                    return false;
                }
            }

            var bytes = pixelType == ExrConstants.PixelTypeHalf ? 2 : 4;
            channels.Add(new ExrChannel(name, pixelType, bytes));
        }

        error = DecodeError.None;
        return true;
    }

    private static int FindChannel(List<ExrChannel> channels, string name)
    {
        for (var i = 0; i < channels.Count; i++)
        {
            if (channels[i].Name == name)
            {
                return i;
            }
        }

        return -1;
    }

    private static bool TryReadCString(ReadOnlySpan<byte> data, ref int position, out string value)
    {
        var start = position;
        while (position < data.Length && data[position] != 0)
        {
            position++;
            if (position - start > MaxNameLength)
            {
                value = string.Empty;
                return false;
            }
        }

        if (position >= data.Length)
        {
            value = string.Empty;
            return false;
        }

        value = Encoding.ASCII.GetString(data.Slice(start, position - start));
        position++;
        return true;
    }
}
