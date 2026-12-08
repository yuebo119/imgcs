// WebP 元数据块提取（ADR-018）：ICCP / EXIF / XMP 块。
// 独立于 WebpContainer 的解析流程；只做块定位与切片，不参与解码热路径。
using ImgCs.Primitives.Metadata;

namespace ImgCs.Codecs.Webp;

internal static class WebpMetadata
{
    private static ReadOnlySpan<byte> Iccp => "ICCP"u8;

    private static ReadOnlySpan<byte> Exif => "EXIF"u8;

    private static ReadOnlySpan<byte> Xmp => "XMP "u8;

    /// <summary>只判定是否携带 ICCP（ADR-035，IR-03）：只扫块头，不切片载荷。</summary>
    public static bool HasIccProfile(ReadOnlySpan<byte> span)
    {
        if (span.Length < 12) return false;
        if (!span[..4].SequenceEqual("RIFF"u8) || !span.Slice(8, 4).SequenceEqual("WEBP"u8)) return false;

        var riffSize = ReadUInt32(span, 4);
        var end = (long)riffSize + 8;
        if (end > span.Length || end < 12) end = span.Length;

        var position = 12L;
        while (position + 8 <= end)
        {
            var fourCc = span.Slice((int)position, 4);
            var chunkSize = ReadUInt32(span, (int)position + 4);
            if (position + 8 + chunkSize > end) break;
            if (fourCc.SequenceEqual(Iccp)) return true;
            position += 8 + chunkSize + (chunkSize & 1);
        }

        return false;
    }

    /// <summary>
    /// 只读 Orientation 的轻量入口（ADR-035）：只扫 EXIF 块，不切 ICC 与 XMP，也不产生分配。
    /// RIFF 块顺序不固定，循环扫到 EXIF 或容器末尾为止。
    /// </summary>
    public static int ReadOrientation(ReadOnlySpan<byte> span)
    {
        if (span.Length < 12) return 1;
        if (!span[..4].SequenceEqual("RIFF"u8) || !span.Slice(8, 4).SequenceEqual("WEBP"u8)) return 1;

        var riffSize = ReadUInt32(span, 4);
        var end = (long)riffSize + 8;
        if (end > span.Length || end < 12) end = span.Length;

        var position = 12L;
        while (position + 8 <= end)
        {
            var fourCc = span.Slice((int)position, 4);
            var chunkSize = ReadUInt32(span, (int)position + 4);
            var payloadStart = position + 8;
            if (payloadStart + chunkSize > end) break;

            if (fourCc.SequenceEqual(Exif) && chunkSize > 0 && chunkSize <= int.MaxValue)
            {
                var payload = span.Slice((int)payloadStart, (int)chunkSize);
                if (payload.Length > 6 && payload[..6].SequenceEqual("Exif\0\0"u8))
                {
                    return ExifReader.ReadOrientation(payload[6..]);
                }

                return ExifReader.ReadOrientation(payload);
            }

            position = payloadStart + chunkSize + (chunkSize & 1);
        }

        return 1;
    }

    public static bool TryRead(ReadOnlyMemory<byte> data, out ImageMetadata metadata, out DecodeError error)
    {
        metadata = ImageMetadata.Empty;
        error = DecodeError.None;
        var span = data.Span;
        if (span.Length < 12) return true;
        if (!span[..4].SequenceEqual("RIFF"u8) || !span.Slice(8, 4).SequenceEqual("WEBP"u8)) return true;

        var riffSize = ReadUInt32(span, 4);
        var end = (long)riffSize + 8;
        if (end > span.Length || end < 12) end = span.Length;

        ReadOnlyMemory<byte> icc = default;
        ReadOnlyMemory<byte> exif = default;
        ReadOnlyMemory<byte> xmp = default;
        var orientation = 1;

        var position = 12L;
        while (position + 8 <= end)
        {
            var fourCc = span.Slice((int)position, 4);
            var chunkSize = ReadUInt32(span, (int)position + 4);
            var payloadStart = position + 8;
            if (payloadStart + chunkSize > end) break;

            if (chunkSize > 0 && chunkSize <= int.MaxValue)
            {
                var length = (int)chunkSize;
                var start = (int)payloadStart;
                if (fourCc.SequenceEqual(Iccp))
                {
                    icc = data.Slice(start, length);
                }
                else if (fourCc.SequenceEqual(Exif))
                {
                    // WebP 的 EXIF 块通常带 "Exif\0\0" 前缀，也可能不带；按需剥掉。
                    var payload = span.Slice(start, length);
                    if (payload.Length > 6 && payload[..6].SequenceEqual("Exif\0\0"u8))
                    {
                        exif = data.Slice(start + 6, length - 6);
                        orientation = ExifReader.ReadOrientation(payload[6..]);
                    }
                    else
                    {
                        exif = data.Slice(start, length);
                        orientation = ExifReader.ReadOrientation(payload);
                    }
                }
                else if (fourCc.SequenceEqual(Xmp))
                {
                    xmp = data.Slice(start, length);
                }
            }

            // RIFF 块按偶数字节对齐
            position = payloadStart + chunkSize + (chunkSize & 1);
        }

        metadata = new ImageMetadata(icc, exif, xmp, orientation);
        return true;
    }

    private static uint ReadUInt32(ReadOnlySpan<byte> data, int offset) =>
        (uint)(data[offset] | (data[offset + 1] << 8) | (data[offset + 2] << 16) | (data[offset + 3] << 24));
}
