// 测试侧 BigTIFF 构造器（ADR-020）：头 16 字节、IFD 条目 20 字节、计数字段 8 字节、
// 偏移字段 8 字节、LONG8 类型的 StripOffsets/StripByteCounts。未压缩 RGB 条带。
using System.Buffers.Binary;

namespace ImgCs.TestKit;

public static class BigTiffWriter
{
    public static byte[] Write(IReadOnlyList<(byte[] Rgb, int Width, int Height)> pages, bool bigEndian = false) =>
        Write(pages, orientations: null, bigEndian);

    /// <summary>写 BigTIFF；<paramref name="orientations"/> 非 null 时每页追加 Orientation(274)（ADR-036）。</summary>
    public static byte[] Write(IReadOnlyList<(byte[] Rgb, int Width, int Height)> pages, IReadOnlyList<byte>? orientations, bool bigEndian = false)
    {
        if (pages.Count == 0) throw new ArgumentException("至少一页", nameof(pages));
        if (orientations is not null && orientations.Count != pages.Count)
        {
            throw new ArgumentException("Orientation 数量必须与页数一致", nameof(orientations));
        }

        // IFD：条目数(8) + 每页 9 条目（带 Orientation 时 10）× 20 + next IFD 偏移(8)
        var hasOrientation = orientations is not null;
        var entryCount = hasOrientation ? 10 : 9;
        var ifdSize = 8 + entryCount * 20 + 8;
        const int headerSize = 16;

        var pageIfdOffsets = new long[pages.Count];
        var pageDataOffsets = new long[pages.Count];
        long cursor = headerSize;
        for (var i = 0; i < pages.Count; i++)
        {
            pageIfdOffsets[i] = cursor;
            cursor += ifdSize;
            pageDataOffsets[i] = cursor;
            cursor += pages[i].Rgb.Length;
        }

        var output = new byte[cursor];
        var big = bigEndian;

        // 头：字节序(2) 魔数 43(2) 偏移宽度 8(2) 保留 0(2) 首个 IFD 偏移(8)
        output[0] = (byte)(big ? 'M' : 'I');
        output[1] = (byte)(big ? 'M' : 'I');
        WriteUInt16(output, 2, 43, big);
        WriteUInt16(output, 4, 8, big);   // 偏移宽度
        WriteUInt16(output, 6, 0, big);   // 保留
        WriteInt64(output, 8, pageIfdOffsets[0], big);

        for (var page = 0; page < pages.Count; page++)
        {
            var (rgb, width, height) = pages[page];
            var ifd = (int)pageIfdOffsets[page];

            WriteInt64(output, ifd, entryCount, big);

            var entry = ifd + 8;
            WriteEntry(output, entry, 256, type: 4, (uint)width, big); entry += 20;              // ImageWidth (LONG)
            WriteEntry(output, entry, 257, type: 4, (uint)height, big); entry += 20;             // ImageLength
            WriteEntry(output, entry, 258, type: 3, 8, big); entry += 20;                        // BitsPerSample (SHORT)
            WriteEntry(output, entry, 259, type: 3, 1, big); entry += 20;                        // Compression = none
            WriteEntry(output, entry, 262, type: 3, 2, big); entry += 20;                        // Photometric = RGB
            WriteEntry(output, entry, 273, type: 16, (ulong)pageDataOffsets[page], big); entry += 20; // StripOffsets (LONG8)
            WriteEntry(output, entry, 277, type: 3, 3, big); entry += 20;                        // SamplesPerPixel
            WriteEntry(output, entry, 278, type: 4, (uint)height, big); entry += 20;             // RowsPerStrip
            WriteEntry(output, entry, 279, type: 16, (ulong)rgb.Length, big); entry += 20;       // StripByteCounts (LONG8)
            if (hasOrientation)
            {
                WriteEntry(output, entry, 274, type: 3, orientations![page], big); entry += 20; // Orientation (SHORT)
            }

            var nextIfd = page + 1 < pages.Count ? pageIfdOffsets[page + 1] : 0;
            WriteInt64(output, ifd + 8 + entryCount * 20, nextIfd, big);

            rgb.CopyTo(output.AsSpan((int)pageDataOffsets[page]));
        }

        return output;
    }

    /// <summary>
    /// 写一个 20 字节条目：tag(2) type(2) count(8) value(8)。
    /// SHORT（type 3）的值内联在值字段的<b>起始</b> 2 字节（TIFF 6.0 / BigTIFF 规范），
    /// 不能按 64 位整数写——大端下按 64 位写会把值放到末尾，解析器读起始 2 字节得 0。
    /// </summary>
    private static void WriteEntry(byte[] output, int offset, ushort tag, ushort type, ulong value, bool big)
    {
        WriteUInt16(output, offset, tag, big);
        WriteUInt16(output, offset + 2, type, big);
        WriteInt64(output, offset + 4, 1, big);   // count = 1

        if (type == 3)
        {
            // SHORT：起始 2 字节，其余 6 字节补 0。
            WriteUInt16(output, offset + 12, (ushort)value, big);
            for (var i = 2; i < 8; i++) output[offset + 12 + i] = 0;
        }
        else
        {
            WriteInt64(output, offset + 12, (long)value, big);
        }
    }

    private static void WriteUInt16(byte[] output, int offset, ushort value, bool big)
    {
        if (big) BinaryPrimitives.WriteUInt16BigEndian(output.AsSpan(offset), value);
        else BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(offset), value);
    }

    private static void WriteInt64(byte[] output, int offset, long value, bool big)
    {
        if (big) BinaryPrimitives.WriteInt64BigEndian(output.AsSpan(offset), value);
        else BinaryPrimitives.WriteInt64LittleEndian(output.AsSpan(offset), value);
    }
}
