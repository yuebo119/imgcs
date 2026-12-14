// TIFF 元数据标签提取（ADR-018）：34675(ICC) / 34665(ExifIFD) / 700(XMP) / 274(Orientation)。
// 独立遍历 IFD0，不经过 TiffParser——后者会对多页与 Orientation 2-8 直接拒绝，
// 而元数据读取不应因这些限制失败。
// 审计修复（2026-12-14）：读取路径统一走 TiffLayout，支持 BigTIFF（魔数 43、20 字节条目、
// 8 字节计数与偏移）；三处 IFD 遍历收敛到 TryOpenIfd 单一入口（pageIndex 沿链定位）。
namespace ImgCs.Codecs.Tiff;

internal static class TiffMetadata
{
    private const ushort TagXmp = 700;
    private const ushort TagExifIfd = 34665;
    private const ushort TagIcc = 34675;
    private const long MaxEntries = 1 << 20;

    /// <summary>只判定目标页 IFD 是否含 ICC 标签（ADR-035，IR-03；审计修复 2026-12-14 支持多页）。</summary>
    public static bool HasIccProfile(ReadOnlySpan<byte> span, int pageIndex = 0)
    {
        if (!TryOpenIfd(span, pageIndex, out var layout, out var entriesStart, out var entryCount)) return false;

        for (var i = 0; i < entryCount; i++)
        {
            if (ReadUInt16(span, entriesStart + i * layout.EntrySize, layout.LittleEndian) == TagIcc) return true;
        }

        return false;
    }

    public static bool TryRead(ReadOnlyMemory<byte> data, out ImageMetadata metadata, out DecodeError error)
    {
        metadata = ImageMetadata.Empty;
        error = DecodeError.None;
        var span = data.Span;
        if (!TryOpenIfd(span, 0, out var layout, out var entriesStart, out var entryCount)) return true;

        ReadOnlyMemory<byte> icc = default;
        ReadOnlyMemory<byte> xmp = default;
        var orientation = 1;

        for (var i = 0; i < entryCount; i++)
        {
            var offset = entriesStart + i * layout.EntrySize;
            var tag = ReadUInt16(span, offset, layout.LittleEndian);
            var type = ReadUInt16(span, offset + 2, layout.LittleEndian);
            var count = ReadCountAt(span, offset + 4, layout);
            if (count <= 0) continue;

            switch (tag)
            {
                case 274:
                    // Orientation：SHORT，值内联在值字段前 2 字节
                    if (type == 3)
                    {
                        var value = ReadUInt16(span, offset + layout.ValueFieldOffset, layout.LittleEndian);
                        if (value is >= 1 and <= 8) orientation = value;
                    }

                    break;

                case TagIcc:
                    if (TryGetBlock(data, span, layout, offset, type, count, out var iccBlock)) icc = iccBlock;
                    break;

                case TagXmp:
                    if (TryGetBlock(data, span, layout, offset, type, count, out var xmpBlock)) xmp = xmpBlock;
                    break;

                case TagExifIfd:
                    if (TryReadExifSubOrientation(span, layout, offset, type, count, out var subOrientation))
                    {
                        orientation = subOrientation;
                    }

                    break;
            }
        }

        metadata = new ImageMetadata(icc, default, xmp, orientation);
        return true;
    }

    /// <summary>IFD 定位：pageIndex 沿 next IFD 链前进，返回该页布局、条目表起点与条目数。</summary>
    private static bool TryOpenIfd(ReadOnlySpan<byte> span, int pageIndex, out TiffLayout layout, out int entriesStart, out int entryCount)
    {
        layout = default;
        entriesStart = 0;
        entryCount = 0;
        if (span.Length < 8 || pageIndex < 0) return false;

        var little = span[0] == (byte)'I' && span[1] == (byte)'I';
        var big = span[0] == (byte)'M' && span[1] == (byte)'M';
        if (!little && !big) return false;

        var magic = ReadUInt16(span, 2, little);
        if (!TiffLayout.TryCreate(little, magic, out layout)) return false;
        if (span.Length < layout.HeaderSize) return false;

        var ifdOffset = layout.IsBigTiff ? ReadInt64(span, 8, little) : ReadInt32(span, 4, little);
        for (var page = 0; page < pageIndex; page++)
        {
            if (!TryReadIfdHeader(span, ifdOffset, layout, out _, out var next)) return false;
            if (next == 0) return false; // 链已结束，页索引越界
            ifdOffset = next;
        }

        if (!TryReadIfdHeader(span, ifdOffset, layout, out var entries, out _)) return false;
        var count = ReadCountAt(span, (int)ifdOffset, layout);
        entriesStart = entries;
        entryCount = (int)count;
        return true;
    }

    /// <summary>校验单个 IFD 头并返回条目表起点与 next IFD 偏移（0 表示链尾）。</summary>
    private static bool TryReadIfdHeader(ReadOnlySpan<byte> span, long ifdOffset, TiffLayout layout, out int entriesStart, out long nextOffset)
    {
        entriesStart = 0;
        nextOffset = 0;
        if (ifdOffset <= 0 || ifdOffset > span.Length - layout.EntryCountSize) return false;

        var count = ReadCountAt(span, (int)ifdOffset, layout);
        if (count <= 0 || count > MaxEntries || count > int.MaxValue) return false;

        var start = (int)ifdOffset + layout.EntryCountSize;
        if (start + count * layout.EntrySize > span.Length) return false;

        var nextPosition = start + (int)(count * layout.EntrySize);
        if (nextPosition > span.Length - layout.NextIfdSize) return false;
        nextOffset = layout.IsBigTiff
            ? ReadInt64(span, nextPosition, layout.LittleEndian)
            : ReadInt32(span, nextPosition, layout.LittleEndian);

        entriesStart = start;
        return nextOffset >= 0;
    }

    /// <summary>读取变长标签的原始字节：不超过值字段宽度时内联，否则按偏移指向数据区。</summary>
    private static bool TryGetBlock(
        ReadOnlyMemory<byte> data,
        ReadOnlySpan<byte> span,
        TiffLayout layout,
        int entryOffset,
        int type,
        long count,
        out ReadOnlyMemory<byte> block)
    {
        block = default;
        var elementSize = type switch
        {
            1 or 2 or 6 or 7 => 1,
            3 or 8 => 2,
            4 or 9 or 11 => 4,
            5 or 10 or 12 => 8,
            16 or 17 or 18 => 8,
            _ => 0,
        };
        if (elementSize == 0) return false;

        var byteCount = (long)count * elementSize;
        if (byteCount <= 0 || byteCount > int.MaxValue) return false;

        if (byteCount <= layout.ValueFieldSize)
        {
            block = data.Slice(entryOffset + layout.ValueFieldOffset, (int)byteCount);
            return true;
        }

        var valueOffset = layout.IsBigTiff
            ? ReadInt64(span, entryOffset + layout.ValueFieldOffset, layout.LittleEndian)
            : ReadInt32(span, entryOffset + layout.ValueFieldOffset, layout.LittleEndian);
        if (valueOffset < 0 || valueOffset > span.Length || valueOffset + byteCount > span.Length) return false;
        block = data.Slice((int)valueOffset, (int)byteCount);
        return true;
    }

    /// <summary>
    /// 读取 ExifIFD 子 IFD 里的 Orientation。TIFF 的 EXIF 不是独立块——整个 TIFF 文件
    /// 本身就是 EXIF 容器，因此 <see cref="ImageMetadata.Exif"/> 对 TIFF 保持为空，
    /// 只把 Orientation 这一个标量提取出来。
    /// </summary>
    private static bool TryReadExifSubOrientation(
        ReadOnlySpan<byte> span,
        TiffLayout layout,
        int entryOffset,
        int type,
        long count,
        out int orientation)
    {
        orientation = 1;
        if (type != 4 && type != 13 && type != 16) return false;
        if (count < 1) return false;

        var subIfdOffset = layout.IsBigTiff
            ? ReadInt64(span, entryOffset + layout.ValueFieldOffset, layout.LittleEndian)
            : ReadInt32(span, entryOffset + layout.ValueFieldOffset, layout.LittleEndian);
        if (subIfdOffset <= 0 || subIfdOffset > span.Length - layout.EntryCountSize) return false;

        var subCount = ReadCountAt(span, (int)subIfdOffset, layout);
        if (subCount <= 0 || subCount > MaxEntries || subCount > int.MaxValue) return false;

        var entriesStart = (int)subIfdOffset + layout.EntryCountSize;
        if (entriesStart + subCount * layout.EntrySize > span.Length) return false;

        for (var i = 0; i < subCount; i++)
        {
            var offset = entriesStart + i * layout.EntrySize;
            if (ReadUInt16(span, offset, layout.LittleEndian) != 274) continue;
            if (ReadUInt16(span, offset + 2, layout.LittleEndian) != 3) continue;
            if (ReadCountAt(span, offset + 4, layout) < 1) continue;
            var value = ReadUInt16(span, offset + layout.ValueFieldOffset, layout.LittleEndian);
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
    public static int ReadOrientation(ReadOnlySpan<byte> span, int pageIndex = 0)
    {
        if (!TryOpenIfd(span, pageIndex, out var layout, out var entriesStart, out var entryCount)) return 1;

        var orientation = 1;
        for (var i = 0; i < entryCount; i++)
        {
            var offset = entriesStart + i * layout.EntrySize;
            var tag = ReadUInt16(span, offset, layout.LittleEndian);
            var type = ReadUInt16(span, offset + 2, layout.LittleEndian);
            var count = ReadCountAt(span, offset + 4, layout);
            if (count <= 0) continue;

            if (tag == 274 && type == 3)
            {
                var value = ReadUInt16(span, offset + layout.ValueFieldOffset, layout.LittleEndian);
                if (value is >= 1 and <= 8) orientation = value;
            }
            else if (tag == TagExifIfd && TryReadExifSubOrientation(span, layout, offset, type, count, out var sub))
            {
                orientation = sub;
            }
        }

        return orientation;
    }

    /// <summary>条目计数字段：经典 2 字节（≤65535），BigTIFF 8 字节；超 int 上限返回 -1。</summary>
    private static long ReadCountAt(ReadOnlySpan<byte> span, int offset, TiffLayout layout)
    {
        if (!layout.IsBigTiff) return ReadUInt16(span, offset, layout.LittleEndian);
        var wide = ReadInt64(span, offset, layout.LittleEndian);
        return wide > int.MaxValue ? -1 : wide;
    }

    private static ushort ReadUInt16(ReadOnlySpan<byte> data, int offset, bool little) =>
        little
            ? (ushort)(data[offset] | (data[offset + 1] << 8))
            : (ushort)((data[offset] << 8) | data[offset + 1]);

    private static int ReadInt32(ReadOnlySpan<byte> data, int offset, bool little) =>
        little
            ? data[offset] | (data[offset + 1] << 8) | (data[offset + 2] << 16) | (data[offset + 3] << 24)
            : (data[offset] << 24) | (data[offset + 1] << 16) | (data[offset + 2] << 8) | data[offset + 3];

    private static long ReadInt64(ReadOnlySpan<byte> data, int offset, bool little)
    {
        if (little)
        {
            var low = (uint)ReadInt32(data, offset, true);
            var high = (uint)ReadInt32(data, offset + 4, true);
            return (long)(((ulong)high << 32) | low);
        }

        var highBig = (uint)ReadInt32(data, offset, false);
        var lowBig = (uint)ReadInt32(data, offset + 4, false);
        return (long)(((ulong)highBig << 32) | lowBig);
    }
}
