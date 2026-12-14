using System.Buffers.Binary;

namespace ImgCs.Codecs.Exr;

/// <summary>EXR 头部解析：scanline 与单 level tiled、单部件、RGBA 通道；拒绝 deep/multipart/多级 tiled。</summary>
internal static partial class ExrParser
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

        if ((version & (ExrConstants.DeepFlag | ExrConstants.MultipartFlag)) != 0)
        {
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        // tiled 与 scanline 的块表结构不同，由 version 标志决定；多级 tiled 由 tiles 属性的
        // level mode 再拒绝（见下）。
        var isTiled = (version & ExrConstants.TiledFlag) != 0;

        var position = 8;
        var channels = new List<ExrChannel>();
        var compression = -1;
        var lineOrder = 0;
        var hasWindow = false;
        var xMin = 0;
        var yMin = 0;
        var xMax = 0;
        var yMax = 0;
        var hasTiles = false;
        var tileWidth = 0;
        var tileHeight = 0;
        var tileLevelMode = 0;
        var seenAttributes = new HashSet<string>(StringComparer.Ordinal);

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

            // 审计修复（2026-12-14）：重复属性曾静默后写覆盖（channels 因重名检查意外拒绝），
            // 规范要求属性名唯一，重复即数据非法。
            if (!seenAttributes.Add(name))
            {
                error = DecodeError.InvalidData;
                return false;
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

                case "tiles":
                    // tiledesc：xSize uint32、ySize uint32、mode uint8。mode 低 4 位是 level
                    // mode（0 = ONE_LEVEL），高 4 位是 rounding（只对 mipmap 有意义）。
                    if (type != "tiledesc" || size < 9)
                    {
                        error = DecodeError.InvalidData;
                        return false;
                    }

                    var tileWidthValue = BinaryPrimitives.ReadUInt32LittleEndian(value);
                    var tileHeightValue = BinaryPrimitives.ReadUInt32LittleEndian(value[4..]);
                    if (tileWidthValue == 0 || tileHeightValue == 0 ||
                        tileWidthValue > int.MaxValue || tileHeightValue > int.MaxValue)
                    {
                        error = DecodeError.InvalidData;
                        return false;
                    }

                    tileWidth = (int)tileWidthValue;
                    tileHeight = (int)tileHeightValue;
                    tileLevelMode = value[8] & 0x0F;
                    hasTiles = true;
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

        // 审计修复（2026-12-14）：曾对任意非 HALF 通道即报 32 位，附加通道（如 Z 或 mask）
        // 会把半精度 RGB 误报为 32 位。按 R/G/B 主通道判定；主通道混合时取最高位深。
        var bitsPerChannel = 16;
        foreach (var channel in channels)
        {
            if (channel.Name is "R" or "G" or "B" && channel.PixelType != ExrConstants.PixelTypeHalf)
            {
                bitsPerChannel = 32;
            }
        }

        int blockHeight;
        int blockCount;
        var tileColumns = 0;
        var tileRows = 0;
        if (isTiled)
        {
            if (!hasTiles)
            {
                error = DecodeError.InvalidData;
                return false;
            }

            // 只做 ONE_LEVEL。MIPMAP/RIPMAP 每级有自己的 tile 网格与偏移表，属独立结构。
            if (tileLevelMode != 0)
            {
                error = DecodeError.UnsupportedFeature;
                return false;
            }

            // 规范要求 tiled 图像的 lineOrder 为 INCREASING_Y。
            if (lineOrder != 0)
            {
                error = DecodeError.UnsupportedFeature;
                return false;
            }

            tileColumns = (int)((width + tileWidth - 1) / tileWidth);
            tileRows = (int)((height + tileHeight - 1) / tileHeight);
            var tileTotal = (long)tileColumns * tileRows;
            if (tileTotal <= 0 || tileTotal > int.MaxValue)
            {
                error = DecodeError.DimensionTooLarge;
                return false;
            }

            blockHeight = tileHeight;
            blockCount = (int)tileTotal;
        }
        else
        {
            blockHeight = compression == ExrConstants.CompressionZip ? 16 : 1;
            // height 可达 int.MaxValue：(int)height + blockHeight - 1 在 int 内回绕为负 → 负块数数组。
            // 先 long 化再向上取整，块数以 long 参与后续表长校验，超界在数值上先被截断拒绝。
            var heightLong = (int)height;
            if (heightLong < 0 || heightLong > int.MaxValue - blockHeight) { error = DecodeError.DimensionTooLarge; return false; }
            blockCount = ((int)height + blockHeight - 1) / blockHeight;
        }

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
            position,
            isTiled,
            tileWidth,
            tileHeight,
            tileColumns,
            tileRows);
        error = DecodeError.None;
        return true;
    }
}
