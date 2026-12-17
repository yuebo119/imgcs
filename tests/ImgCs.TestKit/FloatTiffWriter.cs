// 测试侧浮点 TIFF 构造器（ADR-016 / ADR-036）：RGB 32 位 IEEE 浮点单条带，带 Orientation 标签。
using System.Buffers.Binary;

namespace ImgCs.TestKit;

/// <summary>生成最小合法浮点 TIFF（小端、未压缩、RGB float、单条带），供方向与布局测试使用。</summary>
public static class FloatTiffWriter
{
    public static byte[] Write(float[] rgba, int width, int height, byte orientation = 1)
    {
        if (rgba.Length < width * height * 4) throw new ArgumentException("RGBA 缓冲不足", nameof(rgba));
        if (orientation is < 1 or > 8) throw new ArgumentOutOfRangeException(nameof(orientation));

        const int entryCount = 12;
        const int ifdOffset = 8;
        var ifdSize = 2 + entryCount * 12 + 4;
        var bitsOffset = ifdOffset + ifdSize;
        var formatOffset = bitsOffset + 6;
        var pixelOffset = formatOffset + 6;
        var rowBytes = width * 12;
        var pixelBytes = rowBytes * height;
        var output = new byte[pixelOffset + pixelBytes];

        output[0] = (byte)'I';
        output[1] = (byte)'I';
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(2), 42);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(4), ifdOffset);

        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(ifdOffset), entryCount);
        var cursor = ifdOffset + 2;
        cursor = WriteEntry(output, cursor, 256, 3, 1, width);
        cursor = WriteEntry(output, cursor, 257, 3, 1, height);
        cursor = WriteEntry(output, cursor, 258, 3, 3, bitsOffset);
        cursor = WriteEntry(output, cursor, 259, 3, 1, 1);
        cursor = WriteEntry(output, cursor, 262, 3, 1, 2);
        cursor = WriteEntry(output, cursor, 273, 4, 1, pixelOffset);
        cursor = WriteEntry(output, cursor, 274, 3, 1, orientation);
        cursor = WriteEntry(output, cursor, 277, 3, 1, 3);
        cursor = WriteEntry(output, cursor, 278, 3, 1, height);
        cursor = WriteEntry(output, cursor, 279, 4, 1, pixelBytes);
        cursor = WriteEntry(output, cursor, 284, 3, 1, 1);
        WriteEntry(output, cursor, 339, 3, 3, formatOffset);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(ifdOffset + 2 + entryCount * 12), 0);

        for (var i = 0; i < 3; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(bitsOffset + i * 2), 32);
            BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(formatOffset + i * 2), 3);
        }

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var source = (y * width + x) * 4;
                var target = pixelOffset + y * rowBytes + x * 12;
                BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(target), BitConverter.SingleToInt32Bits(rgba[source]));
                BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(target + 4), BitConverter.SingleToInt32Bits(rgba[source + 1]));
                BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(target + 8), BitConverter.SingleToInt32Bits(rgba[source + 2]));
            }
        }

        return output;
    }

    private static int WriteEntry(byte[] data, int offset, ushort tag, ushort type, int count, int value)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset), tag);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset + 2), type);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(offset + 4), count);
        if (type == 3 && count == 1) BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset + 8), (ushort)value);
        else BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(offset + 8), value);
        return offset + 12;
    }
}
