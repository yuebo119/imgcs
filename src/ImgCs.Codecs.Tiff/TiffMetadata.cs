// TIFF 元数据标签提取（ADR-018）：34675(ICC) / 34665(ExifIFD) / 700(XMP) / 274(Orientation)。
// 独立遍历 IFD0，不经过 TiffParser——后者会对多页与 Orientation 2-8 直接拒绝，
// 而元数据读取不应因这些限制失败。
namespace ImgCs.Codecs.Tiff;

internal static class TiffMetadata
{
    private const ushort TagXmp = 700;
    private const ushort TagExifIfd = 34665;
    private const ushort TagIcc = 34675;

    /// <summary>只判定 IFD0 是否含 ICC 标签（ADR-035，IR-03）：只看 entry 表，不读取 profile 载荷。</summary>
    public static bool HasIccProfile(ReadOnlySpan<byte> span)
    {
        if (span.Length < 8) return false;

        var little = span[0] == (byte)'I' && span[1] == (byte)'I';
        var big = span[0] == (byte)'M' && span[1] == (byte)'M';
        if (!little && !big) return false;
        if (ReadUInt16(span, 2, little) != 42) return false;

        var ifdOffset = ReadInt32(span, 4, little);
        if (ifdOffset <= 0 || (long)ifdOffset + 2 > span.Length) return false;

        var entryCount = ReadUInt16(span, ifdOffset, little);
        if (entryCount == 0 || (long)ifdOffset + 2 + entryCount * 12L > span.Length) return false;

        for (var i = 0; i < entryCount; i++)
        {
            if (ReadUInt16(span, ifdOffset + 2 + i * 12, little) == TagIcc) return true;
        }

        return false;
    }

    public static bool TryRead(ReadOnlyMemory<byte> data, out ImageMetadata metadata, out DecodeError error)
    {
        metadata = ImageMetadata.Empty;
        error = DecodeError.None;
        var span = data.Span;
        if (span.Length < 8) return true;

        var little = span[0] == (byte)'I' && span[1] == (byte)'I';
        var big = span[0] == (byte)'M' && span[1] == (byte)'M';
        if (!little && !big) return true;
        if (ReadUInt16(span, 2, little) != 42) return true;

        var ifdOffset = ReadInt32(span, 4, little);
        if (ifdOffset <= 0 || (long)ifdOffset + 2 > span.Length) return true;

        var entryCount = ReadUInt16(span, ifdOffset, little);
        if (entryCount == 0 || (long)ifdOffset + 2 + entryCount * 12L > span.Length) return true;

        ReadOnlyMemory<byte> icc = default;
        ReadOnlyMemory<byte> xmp = default;
        var orientation = 1;

        for (var i = 0; i < entryCount; i++)
        {
            var offset = ifdOffset + 2 + i * 12;
            var tag = ReadUInt16(span, offset, little);
            var type = ReadUInt16(span, offset + 2, little);
            var count = ReadInt32(span, offset + 4, little);
            if (count <= 0) continue;

            switch (tag)
            {
                case 274:
                    // Orientation：SHORT，值内联在值字段前 2 字节
                    if (type == 3)
                    {
                        var value = ReadUInt16(span, offset + 8, little);
                        if (value is >= 1 and <= 8) orientation = value;
                    }

                    break;

                case TagIcc:
                    if (TryGetBlock(data, span, offset, type, count, little, out var iccBlock)) icc = iccBlock;
                    break;

                case TagXmp:
                    if (TryGetBlock(data, span, offset, type, count, little, out var xmpBlock)) xmp = xmpBlock;
                    break;

                case TagExifIfd:
                    if (TryReadExifSubOrientation(span, offset, type, count, little, out var subOrientation))
                    {
                        orientation = subOrientation;
                    }

                    break;
            }
        }

        metadata = new ImageMetadata(icc, default, xmp, orientation);
        return true;
    }

    /// <summary>读取变长标签的原始字节：≤4 字节内联在值字段，否则按偏移指向数据区。</summary>
    private static bool TryGetBlock(
        ReadOnlyMemory<byte> data,
        ReadOnlySpan<byte> span,
        int entryOffset,
        int type,
        int count,
        bool little,
        out ReadOnlyMemory<byte> block)
    {
        block = default;
        var elementSize = type switch
        {
            1 or 2 or 6 or 7 => 1,
            3 or 8 => 2,
            4 or 9 or 11 => 4,
            5 or 10 or 12 => 8,
            _ => 0,
        };
        if (elementSize == 0) return false;

        var byteCount = (long)count * elementSize;
        if (byteCount <= 0 || byteCount > int.MaxValue) return false;

        if (byteCount <= 4)
        {
            block = data.Slice(entryOffset + 8, (int)byteCount);
            return true;
        }

        var valueOffset = ReadInt32(span, entryOffset + 8, little);
        if (valueOffset < 0 || (long)valueOffset + byteCount > span.Length) return false;
        block = data.Slice(valueOffset, (int)byteCount);
        return true;
    }

    /// <summary>
    /// 读取 ExifIFD 子 IFD 里的 Orientation。TIFF 的 EXIF 不是独立块——整个 TIFF 文件
    /// 本身就是 EXIF 容器，因此 <see cref="ImageMetadata.Exif"/> 对 TIFF 保持为空，
    /// 只把 Orientation 这一个标量提取出来。
    /// </summary>
    private static bool TryReadExifSubOrientation(
        ReadOnlySpan<byte> span,
        int entryOffset,
        int type,
        int count,
        bool little,
        out int orientation)
    {
        orientation = 1;
        if (type != 4 && type != 13) return false;
        if (count < 1) return false;

        var subIfdOffset = ReadInt32(span, entryOffset + 8, little);
        if (subIfdOffset <= 0 || (long)subIfdOffset + 2 > span.Length) return false;

        var subCount = ReadUInt16(span, subIfdOffset, little);
        if (subCount == 0 || (long)subIfdOffset + 2 + subCount * 12L > span.Length) return false;

        for (var i = 0; i < subCount; i++)
        {
            var offset = subIfdOffset + 2 + i * 12;
            if (ReadUInt16(span, offset, little) != 274) continue;
            if (ReadUInt16(span, offset + 2, little) != 3) continue;
            if (ReadInt32(span, offset + 4, little) < 1) continue;
            var value = ReadUInt16(span, offset + 8, little);
            if (value is >= 1 and <= 8)
            {
                orientation = value;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 只读 Orientation 的轻量入口，供 <c>DecodeOptions.ApplyOrientation</c> 在解码前判定尺寸。
    /// 不分配、不持有块引用。
    /// </summary>
    public static int ReadOrientation(ReadOnlySpan<byte> span)
    {
        if (span.Length < 8) return 1;

        var little = span[0] == (byte)'I' && span[1] == (byte)'I';
        var big = span[0] == (byte)'M' && span[1] == (byte)'M';
        if (!little && !big) return 1;
        if (ReadUInt16(span, 2, little) != 42) return 1;

        var ifdOffset = ReadInt32(span, 4, little);
        if (ifdOffset <= 0 || (long)ifdOffset + 2 > span.Length) return 1;

        var entryCount = ReadUInt16(span, ifdOffset, little);
        if (entryCount == 0 || (long)ifdOffset + 2 + entryCount * 12L > span.Length) return 1;

        var orientation = 1;
        for (var i = 0; i < entryCount; i++)
        {
            var offset = ifdOffset + 2 + i * 12;
            var tag = ReadUInt16(span, offset, little);
            var type = ReadUInt16(span, offset + 2, little);
            var count = ReadInt32(span, offset + 4, little);
            if (count <= 0) continue;

            if (tag == 274 && type == 3)
            {
                var value = ReadUInt16(span, offset + 8, little);
                if (value is >= 1 and <= 8) orientation = value;
            }
            else if (tag == TagExifIfd && TryReadExifSubOrientation(span, offset, type, count, little, out var sub))
            {
                orientation = sub;
            }
        }

        return orientation;
    }

    private static ushort ReadUInt16(ReadOnlySpan<byte> data, int offset, bool little) =>
        little
            ? (ushort)(data[offset] | (data[offset + 1] << 8))
            : (ushort)((data[offset] << 8) | data[offset + 1]);

    private static int ReadInt32(ReadOnlySpan<byte> data, int offset, bool little) =>
        little
            ? data[offset] | (data[offset + 1] << 8) | (data[offset + 2] << 16) | (data[offset + 3] << 24)
            : (data[offset] << 24) | (data[offset + 1] << 16) | (data[offset + 2] << 8) | data[offset + 3];
}
