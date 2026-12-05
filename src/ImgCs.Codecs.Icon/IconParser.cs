using System.Buffers.Binary;

namespace ImgCs.Codecs.Icon;

/// <summary>
/// ICO/CUR 容器解析。只读头与条目表，不碰条目像素。
/// 多尺寸时选像素面积最大的条目（同面积取靠前者）。
/// </summary>
internal static class IconParser
{
    public const int DirectorySize = 6;
    public const int EntrySize = 16;
    private const int MaxEntryCount = 256;

    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public static bool TryParse(ReadOnlySpan<byte> data, out IconContainer container, out DecodeError error)
    {
        container = default;

        if (data.Length < DirectorySize)
        {
            error = DecodeError.Truncated;
            return false;
        }

        var reserved = BinaryPrimitives.ReadUInt16LittleEndian(data);
        var type = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
        var count = BinaryPrimitives.ReadUInt16LittleEndian(data[4..]);
        if (reserved != 0 || (type != 1 && type != 2) || count == 0 || count > MaxEntryCount)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        var total = DirectorySize + count * EntrySize;
        if (data.Length < total)
        {
            error = DecodeError.Truncated;
            return false;
        }

        var best = default(IconEntry);
        var bestArea = -1;
        for (var i = 0; i < count; i++)
        {
            var o = DirectorySize + i * EntrySize;
            var width = data[o] == 0 ? 256 : data[o];
            var height = data[o + 1] == 0 ? 256 : data[o + 1];
            var hotspotX = BinaryPrimitives.ReadUInt16LittleEndian(data[(o + 4)..]);
            var hotspotY = BinaryPrimitives.ReadUInt16LittleEndian(data[(o + 6)..]);
            var bytesInRes = BinaryPrimitives.ReadInt32LittleEndian(data[(o + 8)..]);
            var imageOffset = BinaryPrimitives.ReadInt32LittleEndian(data[(o + 12)..]);

            if (bytesInRes <= 0 || imageOffset < 0)
            {
                error = DecodeError.InvalidData;
                return false;
            }

            // 条目声明超出数据属长度不足（S-14）：截断归 Truncated，字段非法才归 InvalidData。
            if ((long)imageOffset + bytesInRes > data.Length)
            {
                error = DecodeError.Truncated;
                return false;
            }

            var isPng = bytesInRes >= PngSignature.Length &&
                        data.Slice(imageOffset, PngSignature.Length).SequenceEqual(PngSignature);
            var area = width * height;
            if (area > bestArea)
            {
                bestArea = area;
                best = new IconEntry(width, height, bytesInRes, imageOffset, isPng, hotspotX, hotspotY);
            }
        }

        container = new IconContainer(type == 1 ? ImageFormat.Ico : ImageFormat.Cur, best, count);
        error = DecodeError.None;
        return true;
    }
}
