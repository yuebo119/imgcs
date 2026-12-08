// WebP 元数据写入（ADR-035，IR-02）：VP8X 标志位 + ICCP / EXIF / XMP 块。
// 只负责容器字节布局；策略过滤与 Orientation 归一在 MetadataWriter。
namespace ImgCs.Codecs.Webp;

internal static class WebpMetadataWriter
{
    private const byte FlagAlpha = 0x10;
    private const byte FlagIcc = 0x20;
    private const byte FlagExif = 0x08;
    private const byte FlagXmp = 0x04;

    private static ReadOnlySpan<byte> ExifPrefix => "Exif\0\0"u8;

    /// <summary>是否携带任一可写元数据块。</summary>
    public static bool HasAny(ImageMetadata metadata) =>
        !metadata.IccProfile.IsEmpty || !metadata.Exif.IsEmpty || !metadata.Xmp.IsEmpty;

    /// <summary>VP8X 标志位：alpha 与三个元数据位。</summary>
    public static byte Flags(ImageMetadata metadata, bool hasAlpha, bool hasAnimation)
    {
        var flags = hasAnimation ? (byte)0x02 : (byte)0;
        if (hasAlpha) flags |= FlagAlpha;
        if (!metadata.IccProfile.IsEmpty) flags |= FlagIcc;
        if (!metadata.Exif.IsEmpty) flags |= FlagExif;
        if (!metadata.Xmp.IsEmpty) flags |= FlagXmp;
        return flags;
    }

    /// <summary>元数据块的字节总量（含 8 字节块头与偶数字节补位）。</summary>
    public static long GetChunkBytes(ImageMetadata metadata)
    {
        long total = 0;
        total += ChunkBytes(metadata.IccProfile.Length);
        if (!metadata.Exif.IsEmpty) total += ChunkBytes(ExifPrefix.Length + metadata.Exif.Length);
        total += ChunkBytes(metadata.Xmp.Length);
        return total;
    }

    /// <summary>
    /// 写 VP8X 块（18 字节）。调用方负责按 <see cref="Flags"/> 计算结果决定是否写。
    /// </summary>
    public static int WriteVp8x(Span<byte> destination, int position, byte flags, int width, int height)
    {
        "VP8X"u8.CopyTo(destination[position..]);
        WriteInt32(destination, position + 4, 10);
        destination[position + 8] = flags;
        destination[position + 9] = 0;
        destination[position + 10] = 0;
        destination[position + 11] = 0;
        WriteUInt24(destination, position + 12, width - 1);
        WriteUInt24(destination, position + 15, height - 1);
        return position + 18;
    }

    /// <summary>按 ICCP、EXIF、XMP 顺序写块；超长或被跳过时记警告。</summary>
    public static int WriteChunks(Span<byte> destination, int position, ImageMetadata metadata, out EncodeWarning warnings)
    {
        warnings = EncodeWarning.None;

        var icc = metadata.IccProfile;
        if (!icc.IsEmpty)
        {
            if (icc.Length > MetadataWriter.PngChunkMax)
            {
                warnings |= EncodeWarning.IccTooLarge;
            }
            else
            {
                position = WriteChunk(destination, position, "ICCP"u8, icc.Span);
            }
        }

        var exif = MetadataWriter.NormalizeOrientation(metadata.Exif);
        if (!exif.IsEmpty)
        {
            if (ExifPrefix.Length + exif.Length > MetadataWriter.PngChunkMax)
            {
                warnings |= EncodeWarning.ExifTooLarge;
            }
            else
            {
                var payload = new byte[ExifPrefix.Length + exif.Length];
                ExifPrefix.CopyTo(payload);
                exif.Span.CopyTo(payload.AsSpan(ExifPrefix.Length));
                position = WriteChunk(destination, position, "EXIF"u8, payload);
            }
        }

        var xmp = metadata.Xmp;
        if (!xmp.IsEmpty)
        {
            if (xmp.Length > MetadataWriter.PngChunkMax)
            {
                warnings |= EncodeWarning.XmpTooLarge;
            }
            else
            {
                position = WriteChunk(destination, position, "XMP "u8, xmp.Span);
            }
        }

        return position;
    }

    private static long ChunkBytes(int payloadLength)
    {
        if (payloadLength <= 0) return 0;
        var padded = payloadLength + (payloadLength & 1);
        return 8L + padded;
    }

    private static int WriteChunk(Span<byte> destination, int position, ReadOnlySpan<byte> fourCc, ReadOnlySpan<byte> payload)
    {
        fourCc.CopyTo(destination[position..]);
        WriteInt32(destination, position + 4, payload.Length);
        payload.CopyTo(destination[(position + 8)..]);
        position += 8 + payload.Length;
        if ((payload.Length & 1) != 0)
        {
            destination[position++] = 0;
        }

        return position;
    }

    private static void WriteUInt24(Span<byte> destination, int position, int value)
    {
        destination[position] = (byte)value;
        destination[position + 1] = (byte)(value >> 8);
        destination[position + 2] = (byte)(value >> 16);
    }

    private static void WriteInt32(Span<byte> destination, int position, int value)
    {
        destination[position] = (byte)value;
        destination[position + 1] = (byte)(value >> 8);
        destination[position + 2] = (byte)(value >> 16);
        destination[position + 3] = (byte)(value >> 24);
    }
}
