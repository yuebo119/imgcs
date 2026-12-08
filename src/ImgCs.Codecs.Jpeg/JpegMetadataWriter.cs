// JPEG 元数据段写入（ADR-035，IR-02）：APP2 ICC 分包、APP1 EXIF、APP1 XMP。
// 只负责容器字节布局；策略过滤与 Orientation 归一在 MetadataWriter。
namespace ImgCs.Codecs.Jpeg;

internal static class JpegMetadataWriter
{
    private static ReadOnlySpan<byte> IccIdentifier => "ICC_PROFILE\0"u8;

    private static ReadOnlySpan<byte> ExifIdentifier => "Exif\0\0"u8;

    private static ReadOnlySpan<byte> XmpIdentifier => "http://ns.adobe.com/xap/1.0/\0"u8;

    /// <summary>
    /// 元数据段的字节上界（含 marker 与段长字段）。编码器用它扩容 <c>bound</c>，
    /// 与 <see cref="Write"/> 的规模一致；超限块按跳过处理，不计入。
    /// </summary>
    public static long GetOverhead(ImageMetadata metadata)
    {
        long total = 0;
        var iccLength = metadata.IccProfile.Length;
        if (iccLength > 0)
        {
            var chunks = (iccLength + MetadataWriter.JpegIccChunkMax - 1) / MetadataWriter.JpegIccChunkMax;
            if (chunks <= 255) total += 4L + 14 + iccLength;
        }

        var exifLength = metadata.Exif.Length;
        if (exifLength > 0 && ExifIdentifier.Length + exifLength <= MetadataWriter.JpegApp1PayloadMax)
        {
            total += 4L + ExifIdentifier.Length + exifLength;
        }

        var xmpLength = metadata.Xmp.Length;
        if (xmpLength > 0 && XmpIdentifier.Length + xmpLength <= MetadataWriter.JpegApp1PayloadMax)
        {
            total += 4L + XmpIdentifier.Length + xmpLength;
        }

        return total;
    }

    /// <summary>写 APP2/APP1 元数据段。ICC 按 65519 字节分包，序号与总数各 1 字节。</summary>
    public static void Write(Span<byte> buffer, ref int position, ImageMetadata metadata, out EncodeWarning warnings)
    {
        warnings = EncodeWarning.None;

        var icc = metadata.IccProfile;
        if (!icc.IsEmpty)
        {
            var chunks = (icc.Length + MetadataWriter.JpegIccChunkMax - 1) / MetadataWriter.JpegIccChunkMax;
            if (chunks > 255)
            {
                warnings |= EncodeWarning.IccTooLarge;
            }
            else
            {
                for (var i = 0; i < chunks; i++)
                {
                    var offset = i * MetadataWriter.JpegIccChunkMax;
                    var length = Math.Min(MetadataWriter.JpegIccChunkMax, icc.Length - offset);
                    var payloadLength = IccIdentifier.Length + 2 + length;
                    if (payloadLength > MetadataWriter.JpegApp1PayloadMax) break;

                    buffer[position++] = 0xFF;
                    buffer[position++] = 0xE2;
                    WriteUInt16BigEndian(buffer, ref position, (ushort)(payloadLength + 2));
                    IccIdentifier.CopyTo(buffer[position..]);
                    position += IccIdentifier.Length;
                    buffer[position++] = (byte)(i + 1);
                    buffer[position++] = (byte)chunks;
                    icc.Span.Slice(offset, length).CopyTo(buffer[position..]);
                    position += length;
                }
            }
        }

        var exif = MetadataWriter.NormalizeOrientation(metadata.Exif);
        if (!exif.IsEmpty)
        {
            if (ExifIdentifier.Length + exif.Length > MetadataWriter.JpegApp1PayloadMax)
            {
                warnings |= EncodeWarning.ExifTooLarge;
            }
            else
            {
                WriteApp1(buffer, ref position, ExifIdentifier, exif.Span);
            }
        }

        var xmp = metadata.Xmp;
        if (!xmp.IsEmpty)
        {
            if (XmpIdentifier.Length + xmp.Length > MetadataWriter.JpegApp1PayloadMax)
            {
                warnings |= EncodeWarning.XmpTooLarge;
            }
            else
            {
                WriteApp1(buffer, ref position, XmpIdentifier, xmp.Span);
            }
        }
    }

    private static void WriteApp1(Span<byte> buffer, ref int position, ReadOnlySpan<byte> identifier, ReadOnlySpan<byte> payload)
    {
        buffer[position++] = 0xFF;
        buffer[position++] = 0xE1;
        WriteUInt16BigEndian(buffer, ref position, (ushort)(2 + identifier.Length + payload.Length));
        identifier.CopyTo(buffer[position..]);
        position += identifier.Length;
        payload.CopyTo(buffer[position..]);
        position += payload.Length;
    }

    private static void WriteUInt16BigEndian(Span<byte> buffer, ref int position, ushort value)
    {
        buffer[position++] = (byte)(value >> 8);
        buffer[position++] = (byte)value;
    }
}
