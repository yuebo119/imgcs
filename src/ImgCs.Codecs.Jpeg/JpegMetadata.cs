// JPEG 元数据段提取（ADR-018）：APP1（Exif / XMP）与 APP2（ICC_PROFILE 多段）。
// 独立于 JpegParser 的解析流程，不参与解码热路径。
using ImgCs.Primitives.Metadata;

namespace ImgCs.Codecs.Jpeg;

internal static class JpegMetadata
{
    /// <summary>ICC 多段拼接上限。</summary>
    private const int MaxIccBytes = 4 * 1024 * 1024;

    private static ReadOnlySpan<byte> ExifIdentifier => "Exif\0\0"u8;

    private static ReadOnlySpan<byte> XmpIdentifier => "http://ns.adobe.com/xap/1.0/\0"u8;

    private static ReadOnlySpan<byte> IccIdentifier => "ICC_PROFILE\0"u8;

    public static bool TryRead(ReadOnlyMemory<byte> data, out ImageMetadata metadata, out DecodeError error)
    {
        metadata = ImageMetadata.Empty;
        error = DecodeError.None;
        var span = data.Span;
        if (span.Length < 2 || span[0] != 0xFF || span[1] != JpegMarkers.Soi) return true;

        ReadOnlyMemory<byte> exif = default;
        ReadOnlyMemory<byte> xmp = default;
        var orientation = 1;
        var iccParts = new List<(int Sequence, ReadOnlyMemory<byte> Payload)>();

        var position = 2;
        while (position + 4 <= span.Length)
        {
            if (span[position] != 0xFF)
            {
                position++;
                continue;
            }

            while (position < span.Length && span[position] == 0xFF) position++;
            if (position >= span.Length) break;

            var marker = span[position++];
            if (marker is JpegMarkers.Eoi) break;
            // 无长度的独立标记
            if (marker is 0x01 or (>= 0xD0 and <= 0xD9)) continue;
            // 进入熵编码段后不再有元数据段
            if (marker == JpegMarkers.Sos) break;

            if (position + 2 > span.Length) break;
            var length = (span[position] << 8) | span[position + 1];
            if (length < 2 || position + length > span.Length) break;

            var payloadStart = position + 2;
            var payloadLength = length - 2;

            if (marker == 0xE1 && payloadLength > 0)
            {
                ReadApp1(span.Slice(payloadStart, payloadLength), data, payloadStart, ref exif, ref xmp, ref orientation);
            }
            else if (marker == 0xE2 && payloadLength > 0)
            {
                var payload = span.Slice(payloadStart, payloadLength);
                // 识别符之后还需要段序号与段总数各 1 字节；原条件 > 12 在载荷恰 13 字节时通过，
                // 随后的 payload[14..] 越界（P0-A15）。
                if (payload.Length >= IccIdentifier.Length + 2 && payload.StartsWith(IccIdentifier))
                {
                    // ICC_PROFILE\0 + 段序号(1) + 段总数(1) + 数据
                    var sequence = payload[IccIdentifier.Length];
                    var chunk = payload[(IccIdentifier.Length + 2)..];
                    if (chunk.Length > 0) iccParts.Add((sequence, data.Slice(payloadStart + IccIdentifier.Length + 2, chunk.Length)));
                }
            }

            position += length;
        }

        var icc = ConcatenateIcc(iccParts);
        metadata = new ImageMetadata(icc, exif, xmp, orientation);
        return true;
    }

    /// <summary>
    /// 只判定是否携带 ICC（ADR-035，IR-03）：扫到第一个 ICC_PROFILE APP2 即返回，不读取载荷。
    /// </summary>
    public static bool HasIccProfile(ReadOnlySpan<byte> span)
    {
        if (span.Length < 2 || span[0] != 0xFF || span[1] != JpegMarkers.Soi) return false;

        var position = 2;
        while (position + 4 <= span.Length)
        {
            if (span[position] != 0xFF)
            {
                position++;
                continue;
            }

            while (position < span.Length && span[position] == 0xFF) position++;
            if (position >= span.Length) break;

            var marker = span[position++];
            if (marker is JpegMarkers.Eoi or JpegMarkers.Sos) break;
            if (marker is 0x01 or (>= 0xD0 and <= 0xD9)) continue;

            if (position + 2 > span.Length) break;
            var length = (span[position] << 8) | span[position + 1];
            if (length < 2 || position + length > span.Length) break;

            if (marker == 0xE2 && length - 2 >= IccIdentifier.Length && span.Slice(position + 2, IccIdentifier.Length).SequenceEqual(IccIdentifier))
            {
                return true;
            }

            position += length;
        }

        return false;
    }

    /// <summary>
    /// 只读 Orientation 的轻量入口，供 <c>DecodeOptions.ApplyOrientation</c> 在解码前判定尺寸。
    /// 只扫到第一个含 Exif 标识的 APP1 段即返回，不分配。
    /// </summary>
    public static int ReadOrientation(ReadOnlySpan<byte> span)
    {
        if (span.Length < 2 || span[0] != 0xFF || span[1] != JpegMarkers.Soi) return 1;

        var position = 2;
        while (position + 4 <= span.Length)
        {
            if (span[position] != 0xFF)
            {
                position++;
                continue;
            }

            while (position < span.Length && span[position] == 0xFF) position++;
            if (position >= span.Length) break;

            var marker = span[position++];
            if (marker == JpegMarkers.Eoi || marker == JpegMarkers.Sos) break;
            if (marker is 0x01 or (>= 0xD0 and <= 0xD9)) continue;

            if (position + 2 > span.Length) break;
            var length = (span[position] << 8) | span[position + 1];
            if (length < 2 || position + length > span.Length) break;

            var payloadLength = length - 2;
            if (marker == 0xE1 && payloadLength > ExifIdentifier.Length)
            {
                var payload = span.Slice(position + 2, payloadLength);
                if (payload.StartsWith(ExifIdentifier))
                {
                    return ExifReader.ReadOrientation(payload[ExifIdentifier.Length..]);
                }
            }

            position += length;
        }

        return 1;
    }

    private static void ReadApp1(
        ReadOnlySpan<byte> payload,
        ReadOnlyMemory<byte> data,
        int payloadStart,
        ref ReadOnlyMemory<byte> exif,
        ref ReadOnlyMemory<byte> xmp,
        ref int orientation)
    {
        if (exif.IsEmpty && payload.Length > ExifIdentifier.Length && payload.StartsWith(ExifIdentifier))
        {
            var tiffLength = payload.Length - ExifIdentifier.Length;
            exif = data.Slice(payloadStart + ExifIdentifier.Length, tiffLength);
            orientation = ExifReader.ReadOrientation(payload[ExifIdentifier.Length..]);
            return;
        }

        if (xmp.IsEmpty && payload.Length > XmpIdentifier.Length && payload.StartsWith(XmpIdentifier))
        {
            var xmlLength = payload.Length - XmpIdentifier.Length;
            xmp = data.Slice(payloadStart + XmpIdentifier.Length, xmlLength);
        }
    }

    /// <summary>按段序号拼接 ICC 分段；序号缺失或超限则放弃（不返回半份 profile）。</summary>
    private static ReadOnlyMemory<byte> ConcatenateIcc(List<(int Sequence, ReadOnlyMemory<byte> Payload)> parts)
    {
        if (parts.Count == 0) return default;
        if (parts.Count == 1) return parts[0].Payload;

        parts.Sort((a, b) => a.Sequence.CompareTo(b.Sequence));
        var total = 0L;
        for (var i = 0; i < parts.Count; i++)
        {
            if (parts[i].Sequence != i + 1) return default;
            total += parts[i].Payload.Length;
            if (total > MaxIccBytes) return default;
        }

        var buffer = new byte[total];
        var offset = 0;
        foreach (var part in parts)
        {
            part.Payload.Span.CopyTo(buffer.AsSpan(offset));
            offset += part.Payload.Length;
        }

        return buffer;
    }
}
