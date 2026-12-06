using System.Buffers.Binary;
using ImgCs.Primitives.Memory;

namespace ImgCs.Codecs.Exr;

internal static class ExrDecoder
{
    public static bool TryDecode(ReadOnlySpan<byte> data, ExrHeader header, Span<float> destination, int stride, out DecodeError error)
    {
        if (stride < header.Width * 4 ||
            destination.Length < (long)stride * (header.Height - 1) + header.Width * 4L)
        {
            error = DecodeError.DestinationTooSmall;
            return false;
        }

        for (var block = 0; block < header.BlockCount; block++)
        {
            var ok = header.IsTiled
                ? DecodeTile(data, header, block, destination, stride, out error)
                : DecodeScanlineBlock(data, header, block, destination, stride, out error);
            if (!ok)
            {
                return false;
            }
        }

        error = DecodeError.None;
        return true;
    }

    private static bool DecodeScanlineBlock(
        ReadOnlySpan<byte> data,
        ExrHeader header,
        int block,
        Span<float> destination,
        int stride,
        out DecodeError error)
    {
        var offset = header.Offsets[block];
        if (offset < 0)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        // 块头不完整属长度不足（S-14）。
        if (offset + 8 > data.Length)
        {
            error = DecodeError.Truncated;
            return false;
        }

        var offsetInt = (int)offset;
        var y = BinaryPrimitives.ReadInt32LittleEndian(data[offsetInt..]);
        var dataSize = BinaryPrimitives.ReadInt32LittleEndian(data[(offsetInt + 4)..]);
        if (dataSize < 0 || (long)offsetInt + 8 + dataSize > data.Length)
        {
            error = DecodeError.Truncated;
            return false;
        }

        var payload = data.Slice(offsetInt + 8, dataSize);
        var rowOffset = y - header.YMin;
        if (rowOffset < 0 || rowOffset >= header.Height)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        var rows = header.Compression == ExrConstants.CompressionZip
            ? Math.Min(16, header.YMax - y + 1)
            : 1;
        if (rows <= 0 || rowOffset + rows > header.Height)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        var rawSize = ComputeRawSize(header, header.Width, rows);
        if (rawSize <= 0)
        {
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        using var rawOwner = new PooledBuffer(rawSize);
        var raw = rawOwner.View;
        if (!DecompressBlock(payload, raw, rawSize, header.Compression, dataSize, out var zipMapped, out error))
        {
            return false;
        }

        return ScatterRows(header, raw, rowOffset, rows, 0, header.Width, destination, stride, zipMapped, rawSize, out error);
    }

    /// <summary>
    /// 单个 tile 块：块头为 tileX、tileY、levelX、levelY、dataSize 五个 int32（共 20 字节），
    /// 之后是压缩数据。tile 内样本按扫描线顺序（行优先、每行逐像素、每像素按通道列表），
    /// 与 scanline 块一致，只是行宽与起始列由 tile 决定；边缘 tile 按 dataWindow 裁剪。
    /// </summary>
    private static bool DecodeTile(
        ReadOnlySpan<byte> data,
        ExrHeader header,
        int block,
        Span<float> destination,
        int stride,
        out DecodeError error)
    {
        var offset = header.Offsets[block];
        if (offset < 0)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        if (offset + 20 > data.Length)
        {
            error = DecodeError.Truncated;
            return false;
        }

        var offsetInt = (int)offset;
        var tileX = BinaryPrimitives.ReadInt32LittleEndian(data[offsetInt..]);
        var tileY = BinaryPrimitives.ReadInt32LittleEndian(data[(offsetInt + 4)..]);
        var levelX = BinaryPrimitives.ReadInt32LittleEndian(data[(offsetInt + 8)..]);
        var levelY = BinaryPrimitives.ReadInt32LittleEndian(data[(offsetInt + 12)..]);
        var dataSize = BinaryPrimitives.ReadInt32LittleEndian(data[(offsetInt + 16)..]);

        if (levelX != 0 || levelY != 0)
        {
            error = DecodeError.UnsupportedFeature; // 只做 ONE_LEVEL
            return false;
        }

        if (tileX < 0 || tileX >= header.TileColumns || tileY < 0 || tileY >= header.TileRows)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        if (dataSize < 0 || (long)offsetInt + 20 + dataSize > data.Length)
        {
            error = DecodeError.Truncated;
            return false;
        }

        var pixelX = header.XMin + (long)tileX * header.TileWidth;
        var pixelY = header.YMin + (long)tileY * header.TileHeight;
        var tileWidth = (int)Math.Min(header.TileWidth, header.XMax - pixelX + 1);
        var tileHeight = (int)Math.Min(header.TileHeight, header.YMax - pixelY + 1);
        if (tileWidth <= 0 || tileHeight <= 0)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        var rawSize = ComputeRawSize(header, tileWidth, tileHeight);
        if (rawSize <= 0)
        {
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        var payload = data.Slice(offsetInt + 20, dataSize);
        using var rawOwner = new PooledBuffer(rawSize);
        var raw = rawOwner.View;
        if (!DecompressBlock(payload, raw, rawSize, header.Compression, dataSize, out var zipMapped, out error))
        {
            return false;
        }

        return ScatterRows(
            header,
            raw,
            (int)(pixelY - header.YMin),
            tileHeight,
            (int)(pixelX - header.XMin),
            tileWidth,
            destination,
            stride,
            zipMapped,
            rawSize,
            out error);
    }

    private static int ComputeRawSize(ExrHeader header, int columns, int rows)
    {
        long bytesPerPixel = 0;
        foreach (var channel in header.Channels)
        {
            bytesPerPixel += channel.BytesPerSample;
        }

        var size = (long)columns * rows * bytesPerPixel;
        return size <= int.MaxValue ? (int)size : 0;
    }

    private static bool DecompressBlock(
        ReadOnlySpan<byte> payload,
        Span<byte> raw,
        int rawSize,
        int compression,
        int dataSize,
        out bool zipMapped,
        out DecodeError error)
    {
        zipMapped = false;
        if (compression == ExrConstants.CompressionNone)
        {
            if (dataSize != rawSize)
            {
                error = DecodeError.InvalidData;
                return false;
            }

            payload.CopyTo(raw);
            error = DecodeError.None;
            return true;
        }

        // OpenEXR 在压缩不划算时直接存原始块；此时 dataSize 等于 rawSize。
        if (dataSize == rawSize)
        {
            payload.CopyTo(raw);
            error = DecodeError.None;
            return true;
        }

        if (dataSize > rawSize)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        if (compression == ExrConstants.CompressionRle)
        {
            if (!ExrBlockCodec.TryDecompressRle(payload, raw))
            {
                error = DecodeError.InvalidData;
                return false;
            }

            error = DecodeError.None;
            return true;
        }

        if (!ExrBlockCodec.TryInflate(payload, raw))
        {
            error = DecodeError.InvalidData;
            return false;
        }

        // T-R02：只做反差分（就地），去重排由散射期按映射读取，省整帧 temporary 写 + 读。
        ExrBlockCodec.UnzipDifferenceInPlace(raw);
        zipMapped = true;
        error = DecodeError.None;
        return true;
    }

    /// <summary>
    /// 把一块原始样本散射到目标：scanline 块用 <paramref name="columnOffset"/> = 0 与整行宽，
    /// tiled 块用 tile 的起始列与裁剪后宽度。ZIP 重排映射对块内偏移 <paramref name="rawSize"/>
    /// 生效，与块是扫描线还是 tile 无关。
    /// </summary>
    private static bool ScatterRows(
        ExrHeader header,
        ReadOnlySpan<byte> raw,
        int rowOffset,
        int rows,
        int columnOffset,
        int columns,
        Span<float> destination,
        int stride,
        bool zipMapped,
        int rawSize,
        out DecodeError error)
    {
        var rawOffset = 0;
        // T-R02：ZIP 重排映射（k 偶数→k/2、k 奇数→firstHalf+k/2）；样本最多 4 字节。
        var firstHalf = (rawSize + 1) / 2;
        Span<byte> sample = stackalloc byte[8];
        for (var row = 0; row < rows; row++)
        {
            var destinationRow = (rowOffset + row) * stride;
            for (var x = 0; x < columns; x++)
            {
                destination[destinationRow + (columnOffset + x) * 4 + 3] = 1f;
            }

            for (var c = 0; c < header.Channels.Length; c++)
            {
                var channel = header.Channels[c];
                var component = c == header.RIndex ? 0
                    : c == header.GIndex ? 1
                    : c == header.BIndex ? 2
                    : c == header.AIndex ? 3
                    : -1;

                for (var x = 0; x < columns; x++)
                {
                    if (rawOffset + channel.BytesPerSample > raw.Length)
                    {
                        error = DecodeError.Truncated;
                        return false;
                    }

                    if (component >= 0)
                    {
                        if (zipMapped)
                        {
                            for (var b = 0; b < channel.BytesPerSample; b++)
                            {
                                var k = rawOffset + b;
                                sample[b] = raw[(k & 1) == 0 ? k >> 1 : firstHalf + (k >> 1)];
                            }

                            destination[destinationRow + (columnOffset + x) * 4 + component] =
                                ReadSample(sample[..channel.BytesPerSample], channel.PixelType);
                        }
                        else
                        {
                            destination[destinationRow + (columnOffset + x) * 4 + component] =
                                ReadSample(raw[rawOffset..], channel.PixelType);
                        }
                    }

                    rawOffset += channel.BytesPerSample;
                }
            }
        }

        error = DecodeError.None;
        return true;
    }

    private static float ReadSample(ReadOnlySpan<byte> data, int pixelType) => pixelType switch
    {
        ExrConstants.PixelTypeHalf => (float)BitConverter.UInt16BitsToHalf(BinaryPrimitives.ReadUInt16LittleEndian(data)),
        ExrConstants.PixelTypeFloat => BinaryPrimitives.ReadSingleLittleEndian(data),
        ExrConstants.PixelTypeUint => BinaryPrimitives.ReadUInt32LittleEndian(data),
        _ => 0f,
    };
}
