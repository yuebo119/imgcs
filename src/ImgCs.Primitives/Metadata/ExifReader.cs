namespace ImgCs.Primitives.Metadata;

/// <summary>
/// EXIF Orientation 的最小读取器（ADR-018）。只读 IFD0 的 tag 274 一个字段，
/// 不构建通用标签框架，也不解析其它任何标签。
/// <para>
/// EXIF 块的载荷是 TIFF 结构（EXIF 2.32 §4.6.2）：字节序标记 + 0x002A + IFD0 偏移 +
/// IFD0 条目表。每个条目 12 字节：tag(2) type(2) count(4) value/offset(4)。
/// </para>
/// </summary>
internal static class ExifReader
{
    private const ushort OrientationTag = 274;
    private const ushort TypeShort = 3;

    /// <summary>
    /// 从 TIFF 结构字节读取 Orientation。返回 1 表示正常方向或读取失败——
    /// 元数据损坏不应让解码失败，方向错误比解码失败代价小。
    /// </summary>
    public static int ReadOrientation(ReadOnlySpan<byte> tiff)
    {
        if (tiff.Length < 8) return 1;

        bool little;
        if (tiff[0] == 0x49 && tiff[1] == 0x49) little = true;
        else if (tiff[0] == 0x4D && tiff[1] == 0x4D) little = false;
        else return 1;

        if (ReadUInt16(tiff, 2, little) != 0x002A) return 1;

        var ifdOffset = ReadUInt32(tiff, 4, little);
        if (ifdOffset > int.MaxValue) return 1;
        var ifd = (int)ifdOffset;
        // ifd + 2 的 int 加法在 ifd 接近 int.MaxValue 时回绕为负，绕过守卫（P0-A14）。
        if (ifd < 0 || ifd > tiff.Length - 2) return 1;

        var count = ReadUInt16(tiff, ifd, little);
        var entry = ifd + 2;
        // 条目表之后至少还有 4 字节的 next-IFD 偏移；超出即视为损坏。
        if (entry + (long)count * 12 + 4 > tiff.Length) return 1;

        for (var i = 0; i < count; i++, entry += 12)
        {
            if (ReadUInt16(tiff, entry, little) != OrientationTag) continue;
            if (ReadUInt16(tiff, entry + 2, little) != TypeShort) return 1;
            if (ReadUInt32(tiff, entry + 4, little) < 1) return 1;

            var value = ReadUInt16(tiff, entry + 8, little);
            return value is >= 1 and <= 8 ? value : 1;
        }

        return 1;
    }

    private static ushort ReadUInt16(ReadOnlySpan<byte> data, int offset, bool little) =>
        little
            ? (ushort)(data[offset] | (data[offset + 1] << 8))
            : (ushort)((data[offset] << 8) | data[offset + 1]);

    private static uint ReadUInt32(ReadOnlySpan<byte> data, int offset, bool little) =>
        little
            ? (uint)(data[offset] | (data[offset + 1] << 8) | (data[offset + 2] << 16) | (data[offset + 3] << 24))
            : (uint)((data[offset] << 24) | (data[offset + 1] << 16) | (data[offset + 2] << 8) | data[offset + 3]);
}
