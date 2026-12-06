using System.Buffers.Binary;
using ImgCs.Codecs.Exr;

namespace ImgCs.TestKit;

/// <summary>
/// 构造单 level tiled EXR 流（测试专用）：RGBA 或 RGB、HALF/FLOAT、四种压缩。
/// 结构与公开格式说明一致：version 标志 0x200、tiles 属性（tiledesc）、tile 偏移表、
/// 每 tile 块头 20 字节（tileX/tileY/levelX/levelY/dataSize），块内样本按扫描线顺序排列
/// （行优先、每行逐通道、每通道逐像素）。dataWindow 原点固定为 (0,0)。
/// </summary>
public static class TiledExrWriter
{
    private static readonly string[] ChannelNames = ["A", "B", "G", "R"];
    private static readonly int[] ChannelToComponent = [3, 2, 1, 0];

    public static byte[] Write(
        float[] rgba,
        int width,
        int height,
        int stride,
        ExrPixelType pixelType,
        ExrCompression compression,
        int tileWidth,
        int tileHeight,
        bool includeAlpha = true,
        int levelMode = 0,
        int? firstTileXOverride = null)
    {
        var header = BuildHeader(width, height, pixelType, compression, tileWidth, tileHeight, includeAlpha, levelMode);
        var columns = (width + tileWidth - 1) / tileWidth;
        var rows = (height + tileHeight - 1) / tileHeight;
        var tileCount = columns * rows;

        var blocks = new List<byte[]>(tileCount);
        for (var tileY = 0; tileY < rows; tileY++)
        {
            for (var tileX = 0; tileX < columns; tileX++)
            {
                var pixelX = tileX * tileWidth;
                var pixelY = tileY * tileHeight;
                var tileActualWidth = Math.Min(tileWidth, width - pixelX);
                var tileActualHeight = Math.Min(tileHeight, height - pixelY);
                var raw = BuildRaw(rgba, stride, pixelX, pixelY, tileActualWidth, tileActualHeight, pixelType, includeAlpha);
                var payload = Compress(raw, compression);
                var block = new byte[20 + payload.Length];
                var blockTileX = tileX == 0 && tileY == 0 && firstTileXOverride is int overrideX
                    ? overrideX
                    : tileX;
                BinaryPrimitives.WriteInt32LittleEndian(block, blockTileX);
                BinaryPrimitives.WriteInt32LittleEndian(block.AsSpan(4), tileY);
                BinaryPrimitives.WriteInt32LittleEndian(block.AsSpan(8), 0);
                BinaryPrimitives.WriteInt32LittleEndian(block.AsSpan(12), 0);
                BinaryPrimitives.WriteInt32LittleEndian(block.AsSpan(16), payload.Length);
                payload.CopyTo(block.AsSpan(20));
                blocks.Add(block);
            }
        }

        var total = header.Length + (tileCount * 8);
        foreach (var block in blocks)
        {
            total += block.Length;
        }

        var output = new byte[total];
        header.CopyTo(output, 0);
        var tablePosition = header.Length;
        var dataPosition = tablePosition + (tileCount * 8);
        foreach (var block in blocks)
        {
            BinaryPrimitives.WriteInt64LittleEndian(output.AsSpan(tablePosition), dataPosition);
            tablePosition += 8;
            dataPosition += block.Length;
        }

        var writePosition = header.Length + (tileCount * 8);
        foreach (var block in blocks)
        {
            block.CopyTo(output, writePosition);
            writePosition += block.Length;
        }

        return output;
    }

    private static byte[] BuildRaw(
        float[] rgba,
        int stride,
        int pixelX,
        int pixelY,
        int width,
        int height,
        ExrPixelType pixelType,
        bool includeAlpha)
    {
        // 通道列表固定为 A,B,G,R；无 alpha 时从 B 开始（索引 1）。
        var firstChannel = includeAlpha ? 0 : 1;
        var channelCount = includeAlpha ? 4 : 3;
        var bytesPerSample = pixelType == ExrPixelType.Half ? 2 : 4;
        var raw = new byte[width * height * channelCount * bytesPerSample];
        var position = 0;
        for (var row = 0; row < height; row++)
        {
            var sourceRow = (pixelY + row) * stride;
            for (var channel = firstChannel; channel < 4; channel++)
            {
                var component = ChannelToComponent[channel];
                for (var x = 0; x < width; x++)
                {
                    var value = rgba[sourceRow + ((pixelX + x) * 4) + component];
                    if (pixelType == ExrPixelType.Half)
                    {
                        BinaryPrimitives.WriteUInt16LittleEndian(
                            raw.AsSpan(position),
                            unchecked((ushort)BitConverter.HalfToInt16Bits((Half)value)));
                        position += 2;
                    }
                    else
                    {
                        BinaryPrimitives.WriteSingleLittleEndian(raw.AsSpan(position), value);
                        position += 4;
                    }
                }
            }
        }

        return raw;
    }

    private static byte[] Compress(byte[] raw, ExrCompression compression)
    {
        if (compression == ExrCompression.None)
        {
            return raw;
        }

        if (compression == ExrCompression.Rle)
        {
            var buffer = new byte[raw.Length + (raw.Length / 64) + 16];
            var written = ExrBlockCodec.EncodeRle(raw, buffer);
            return written > 0 && written < raw.Length ? buffer.AsSpan(0, written).ToArray() : raw;
        }

        // ZIPS/ZIP：先做 even/odd 重排与差分，再 zlib 压缩；压缩不划算时存原始块。
        var transformed = new byte[raw.Length];
        ExrBlockCodec.ZipTransform(raw, transformed);
        var deflated = new byte[raw.Length + (raw.Length / 2) + 1024];
        var deflatedSize = ExrBlockCodec.Deflate(transformed, deflated);
        return deflatedSize > 0 && deflatedSize < raw.Length ? deflated.AsSpan(0, deflatedSize).ToArray() : raw;
    }

    private static byte[] BuildHeader(
        int width,
        int height,
        ExrPixelType pixelType,
        ExrCompression compression,
        int tileWidth,
        int tileHeight,
        bool includeAlpha,
        int levelMode)
    {
        var buffer = new byte[4096];
        var position = 0;

        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(position), ExrConstants.Magic);
        position += 4;
        BinaryPrimitives.WriteInt32LittleEndian(
            buffer.AsSpan(position),
            ExrConstants.VersionNumber | ExrConstants.TiledFlag);
        position += 4;

        var channelValue = new byte[4 * 64];
        var channelPosition = 0;
        var pixelTypeValue = pixelType == ExrPixelType.Half ? ExrConstants.PixelTypeHalf : ExrConstants.PixelTypeFloat;
        var firstChannel = includeAlpha ? 0 : 1;
        for (var i = firstChannel; i < 4; i++)
        {
            WriteCString(channelValue, ref channelPosition, ChannelNames[i]);
            BinaryPrimitives.WriteInt32LittleEndian(channelValue.AsSpan(channelPosition), pixelTypeValue);
            channelPosition += 4;
            channelValue[channelPosition++] = 0;
            channelValue[channelPosition++] = 0;
            channelValue[channelPosition++] = 0;
            channelValue[channelPosition++] = 0;
            BinaryPrimitives.WriteInt32LittleEndian(channelValue.AsSpan(channelPosition), 1);
            channelPosition += 4;
            BinaryPrimitives.WriteInt32LittleEndian(channelValue.AsSpan(channelPosition), 1);
            channelPosition += 4;
        }

        channelValue[channelPosition++] = 0;
        WriteAttribute(buffer, ref position, "channels", "chlist", channelValue.AsSpan(0, channelPosition));

        WriteAttribute(buffer, ref position, "compression", "compression", [(byte)compression]);

        var window = new byte[16];
        BinaryPrimitives.WriteInt32LittleEndian(window, 0);
        BinaryPrimitives.WriteInt32LittleEndian(window.AsSpan(4), 0);
        BinaryPrimitives.WriteInt32LittleEndian(window.AsSpan(8), width - 1);
        BinaryPrimitives.WriteInt32LittleEndian(window.AsSpan(12), height - 1);
        WriteAttribute(buffer, ref position, "dataWindow", "box2i", window);
        WriteAttribute(buffer, ref position, "displayWindow", "box2i", window);

        WriteAttribute(buffer, ref position, "lineOrder", "lineOrder", [0]);

        var pixelAspect = new byte[4];
        BinaryPrimitives.WriteSingleLittleEndian(pixelAspect, 1f);
        WriteAttribute(buffer, ref position, "pixelAspectRatio", "float", pixelAspect);

        var screenCenter = new byte[8];
        BinaryPrimitives.WriteSingleLittleEndian(screenCenter, 0f);
        BinaryPrimitives.WriteSingleLittleEndian(screenCenter.AsSpan(4), 0f);
        WriteAttribute(buffer, ref position, "screenWindowCenter", "v2f", screenCenter);

        var screenWidth = new byte[4];
        BinaryPrimitives.WriteSingleLittleEndian(screenWidth, 1f);
        WriteAttribute(buffer, ref position, "screenWindowWidth", "float", screenWidth);

        var tiles = new byte[9];
        BinaryPrimitives.WriteUInt32LittleEndian(tiles, (uint)tileWidth);
        BinaryPrimitives.WriteUInt32LittleEndian(tiles.AsSpan(4), (uint)tileHeight);
        tiles[8] = (byte)levelMode;
        WriteAttribute(buffer, ref position, "tiles", "tiledesc", tiles);

        buffer[position++] = 0;
        return buffer.AsSpan(0, position).ToArray();
    }

    private static void WriteAttribute(byte[] buffer, ref int position, string name, string type, ReadOnlySpan<byte> value)
    {
        WriteCString(buffer, ref position, name);
        WriteCString(buffer, ref position, type);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(position), value.Length);
        position += 4;
        value.CopyTo(buffer.AsSpan(position));
        position += value.Length;
    }

    private static void WriteCString(byte[] buffer, ref int position, string value)
    {
        foreach (var c in value)
        {
            buffer[position++] = (byte)c;
        }

        buffer[position++] = 0;
    }
}
