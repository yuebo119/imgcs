// 测试侧多页 TIFF 构造器（ADR-019）：未压缩 RGB 条带，每页一个 IFD，沿 next IFD 链相连。
using System.Buffers.Binary;

namespace ImgCs.TestKit;

/// <summary>
/// 生成最小合法多页 TIFF（小端、未压缩、RGB 8 位、单条带/页）。
/// 只用于验证多页解析，不追求覆盖 TIFF 全部形态。
/// </summary>
public static class MultiPageTiffWriter
{
    public static byte[] Write(IReadOnlyList<(byte[] Rgb, int Width, int Height)> pages) =>
        Write(pages, orientations: null);

    /// <summary>
    /// 写多页 TIFF；<paramref name="orientations"/> 非 null 时每页追加 Orientation(274) 标签（值 1..8，ADR-036）。
    /// </summary>
    public static byte[] Write(IReadOnlyList<(byte[] Rgb, int Width, int Height)> pages, IReadOnlyList<byte>? orientations)
    {
        if (pages.Count == 0) throw new ArgumentException("至少一页", nameof(pages));
        if (orientations is not null && orientations.Count != pages.Count)
        {
            throw new ArgumentException("Orientation 数量必须与页数一致", nameof(orientations));
        }

        // 布局：头(8) + [每页: IFD + 像素数据]
        // IFD 条目数固定 9（带 Orientation 时 10）：ImageWidth(256) ImageLength(257) BitsPerSample(258) Compression(259)
        // PhotometricInterpretation(262) StripOffsets(273) SamplesPerPixel(277) RowsPerStrip(278)
        // StripByteCounts(279) [Orientation(274)]，最后 4 字节是 next IFD 偏移。
        var hasOrientation = orientations is not null;
        var entryCount = hasOrientation ? 10 : 9;
        var ifdSize = 2 + entryCount * 12 + 4;

        // 先算每页 IFD 起点与数据起点，再一次性写入。
        var pageIfdOffsets = new int[pages.Count];
        var pageDataOffsets = new int[pages.Count];
        var cursor = 8;
        for (var i = 0; i < pages.Count; i++)
        {
            pageIfdOffsets[i] = cursor;
            cursor += ifdSize;
            pageDataOffsets[i] = cursor;
            cursor += pages[i].Rgb.Length;
        }

        var output = new byte[cursor];

        // TIFF 头：II + 42 + 首个 IFD 偏移
        output[0] = (byte)'I';
        output[1] = (byte)'I';
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(2), 42);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(4), pageIfdOffsets[0]);

        for (var page = 0; page < pages.Count; page++)
        {
            var (rgb, width, height) = pages[page];
            var ifd = pageIfdOffsets[page];

            BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(ifd), (ushort)entryCount);

            var entry = ifd + 2;
            WriteShortEntry(output, entry, 256, width); entry += 12;              // ImageWidth
            WriteShortEntry(output, entry, 257, height); entry += 12;             // ImageLength
            WriteLongEntry(output, entry, 258, 8); entry += 12;                   // BitsPerSample（3 个都用 8）
            WriteShortEntry(output, entry, 259, 1); entry += 12;                  // Compression = none
            WriteShortEntry(output, entry, 262, 2); entry += 12;                  // Photometric = RGB
            WriteLongEntry(output, entry, 273, pageDataOffsets[page]); entry += 12; // StripOffsets
            WriteShortEntry(output, entry, 277, 3); entry += 12;                  // SamplesPerPixel
            WriteLongEntry(output, entry, 278, height); entry += 12;              // RowsPerStrip
            WriteLongEntry(output, entry, 279, rgb.Length); entry += 12;          // StripByteCounts
            if (hasOrientation)
            {
                WriteShortEntry(output, entry, 274, orientations![page]); entry += 12; // Orientation
            }

            // next IFD
            var nextIfd = page + 1 < pages.Count ? pageIfdOffsets[page + 1] : 0;
            BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(ifd + 2 + entryCount * 12), nextIfd);

            rgb.CopyTo(output.AsSpan(pageDataOffsets[page]));
        }

        return output;
    }

    /// <summary>SHORT 值内联在值字段的低 2 字节，高 2 字节补 0。</summary>
    private static void WriteShortEntry(byte[] output, int offset, ushort tag, int value)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(offset), tag);
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(offset + 2), 3);  // SHORT
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(offset + 4), 1);   // count
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(offset + 8), (ushort)value);
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(offset + 10), 0);
    }

    private static void WriteLongEntry(byte[] output, int offset, ushort tag, int value)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(offset), tag);
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(offset + 2), 4);  // LONG
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(offset + 4), 1);   // count
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(offset + 8), value);
    }
}
