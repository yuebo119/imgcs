namespace ImgCs;

/// <summary>
/// 编码元数据的策略过滤（ADR-035，IR-02/IR-09）：策略档位、ICC 色彩空间一致性与 Orientation 归一。
/// 三个编码器（JPEG/PNG/WebP）共用本类，容器写块各自实现。
/// </summary>
internal static class MetadataWriter
{
    /// <summary>JPEG APP2 单段数据上限（段长 2 字节含自身，减去标识 14 字节）。</summary>
    internal const int JpegIccChunkMax = 65519;

    /// <summary>JPEG APP1 单段载荷上限（段长含自身 2 字节）。</summary>
    internal const int JpegApp1PayloadMax = 65533;

    /// <summary>PNG 单块数据上限（无实际限制，防御异常输入）。</summary>
    internal const int PngChunkMax = 16 * 1024 * 1024;

    /// <summary>
    /// 按策略过滤元数据：StripAll 返回空；StripLocation 把 EXIF 的 GPS IFD 指针置 0 并删除
    /// XMP 中 <c>exif:GPS</c> 行；ICC 声明 CMYK 或灰度时跳过并记警告。
    /// </summary>
    public static ImageMetadata ApplyPolicy(ImageMetadata metadata, MetadataPolicy policy, out EncodeWarning warnings)
    {
        warnings = EncodeWarning.None;
        if (policy == MetadataPolicy.StripAll || metadata.IsEmpty) return ImageMetadata.Empty;

        var icc = metadata.IccProfile;
        var exif = metadata.Exif;
        var xmp = metadata.Xmp;

        if (!icc.IsEmpty)
        {
            var info = IccProfileReader.Read(icc.Span);
            if (info.IsValid && info.ColorSpace is IccColorSpace.Cmyk or IccColorSpace.Gray)
            {
                icc = default;
                warnings |= EncodeWarning.IccSkippedColorSpace;
            }
        }

        if (policy == MetadataPolicy.StripLocation)
        {
            exif = StripGpsPointer(exif);
            xmp = StripXmpGps(xmp);
        }

        return new ImageMetadata(icc, exif, xmp, metadata.Orientation);
    }

    /// <summary>
    /// 把 EXIF 的 Orientation 归一为 1（写入产物时像素已与显示方向一致）。
    /// EXIF 无 tag 274 时原样返回（缺省即 1）；需要改写时返回独立副本，不修改调用方缓冲。
    /// </summary>
    public static ReadOnlyMemory<byte> NormalizeOrientation(ReadOnlyMemory<byte> exif)
    {
        if (exif.IsEmpty) return exif;

        var span = exif.Span;
        if (span.Length < 8) return exif;

        var little = span[0] == (byte)'I' && span[1] == (byte)'I';
        var big = span[0] == (byte)'M' && span[1] == (byte)'M';
        if (!little && !big) return exif;

        var ifdOffset = ReadInt32(span, 4, little);
        if (ifdOffset <= 0 || (long)ifdOffset + 2 > span.Length) return exif;

        var count = ReadUInt16(span, ifdOffset, little);
        if (count == 0 || (long)ifdOffset + 2 + count * 12L > span.Length) return exif;

        for (var i = 0; i < count; i++)
        {
            var entry = ifdOffset + 2 + i * 12;
            if (ReadUInt16(span, entry, little) != 274) continue;

            // SHORT 且值内联在前 2 字节；已经是 1 时不复制。
            if (ReadUInt16(span, entry + 2, little) != 3 || ReadUInt16(span, entry + 8, little) == 1) return exif;

            var copy = exif.ToArray();
            WriteUInt16(copy, entry + 8, 1, little);
            return copy;
        }

        return exif;
    }

    /// <summary>把 IFD0 的 GPS IFD 指针（tag 34853）置 0；需要改写时返回独立副本。</summary>
    private static ReadOnlyMemory<byte> StripGpsPointer(ReadOnlyMemory<byte> exif)
    {
        if (exif.IsEmpty) return exif;

        var span = exif.Span;
        if (span.Length < 8) return exif;

        var little = span[0] == (byte)'I' && span[1] == (byte)'I';
        var big = span[0] == (byte)'M' && span[1] == (byte)'M';
        if (!little && !big) return exif;

        var ifdOffset = ReadInt32(span, 4, little);
        if (ifdOffset <= 0 || (long)ifdOffset + 2 > span.Length) return exif;

        var count = ReadUInt16(span, ifdOffset, little);
        if (count == 0 || (long)ifdOffset + 2 + count * 12L > span.Length) return exif;

        for (var i = 0; i < count; i++)
        {
            var entry = ifdOffset + 2 + i * 12;
            if (ReadUInt16(span, entry, little) != 34853) continue;
            if (ReadInt32(span, entry + 8, little) == 0) return exif;

            var copy = exif.ToArray();
            WriteInt32(copy, entry + 8, 0, little);
            return copy;
        }

        return exif;
    }

    /// <summary>删除 XMP 中 <c>exif:GPS</c> 开头的行：按行过滤，不做完整 XML 解析。</summary>
    private static ReadOnlyMemory<byte> StripXmpGps(ReadOnlyMemory<byte> xmp)
    {
        if (xmp.IsEmpty) return xmp;
        var text = System.Text.Encoding.UTF8.GetString(xmp.Span);
        if (text.IndexOf("exif:GPS", StringComparison.Ordinal) < 0) return xmp;

        var kept = new List<string>();
        foreach (var line in text.Split('\n'))
        {
            if (line.Contains("exif:GPS", StringComparison.Ordinal)) continue;
            kept.Add(line);
        }

        var result = string.Join('\n', kept);
        return result.Length == 0 ? default : System.Text.Encoding.UTF8.GetBytes(result);
    }

    private static ushort ReadUInt16(ReadOnlySpan<byte> data, int offset, bool little) =>
        little
            ? (ushort)(data[offset] | (data[offset + 1] << 8))
            : (ushort)((data[offset] << 8) | data[offset + 1]);

    private static int ReadInt32(ReadOnlySpan<byte> data, int offset, bool little) =>
        little
            ? data[offset] | (data[offset + 1] << 8) | (data[offset + 2] << 16) | (data[offset + 3] << 24)
            : (data[offset] << 24) | (data[offset + 1] << 16) | (data[offset + 2] << 8) | data[offset + 3];

    private static void WriteUInt16(byte[] target, int offset, int value, bool little)
    {
        if (little)
        {
            target[offset] = (byte)value;
            target[offset + 1] = (byte)(value >> 8);
        }
        else
        {
            target[offset] = (byte)(value >> 8);
            target[offset + 1] = (byte)value;
        }
    }

    private static void WriteInt32(byte[] target, int offset, int value, bool little)
    {
        if (little)
        {
            target[offset] = (byte)value;
            target[offset + 1] = (byte)(value >> 8);
            target[offset + 2] = (byte)(value >> 16);
            target[offset + 3] = (byte)(value >> 24);
        }
        else
        {
            target[offset] = (byte)(value >> 24);
            target[offset + 1] = (byte)(value >> 16);
            target[offset + 2] = (byte)(value >> 8);
            target[offset + 3] = (byte)value;
        }
    }
}
