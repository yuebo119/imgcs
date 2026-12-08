// PNG 元数据块写入（ADR-035，IR-02）：iCCP / eXIf / iTXt（XMP）。
// 只负责块布局与 zlib 压缩；策略过滤与 Orientation 归一在 MetadataWriter。
using System.IO.Compression;
using ImgCs.Core;

namespace ImgCs.Codecs.Png;

internal static class PngMetadataWriter
{
    private const uint Iccp = 0x69434350; // iCCP
    private const uint Exif = 0x65584966; // eXIf
    private const uint Itxt = 0x69545874; // iTXt

    private static ReadOnlySpan<byte> IccName => "ICC"u8;

    private static ReadOnlySpan<byte> XmpKeyword => "XML:com.adobe.xmp"u8;

    /// <summary>元数据块的字节上界。iCCP 压缩后长度未知，按 zlib 最坏膨胀取上界。</summary>
    public static long GetOverhead(ImageMetadata metadata)
    {
        long total = 0;
        var iccLength = metadata.IccProfile.Length;
        if (iccLength > 0)
        {
            var compressedBound = iccLength + iccLength / 1000 + 128;
            total += 12L + IccName.Length + 2 + compressedBound;
        }

        var exifLength = metadata.Exif.Length;
        if (exifLength > 0 && exifLength <= MetadataWriter.PngChunkMax)
        {
            total += 12L + exifLength;
        }

        var xmpLength = metadata.Xmp.Length;
        if (xmpLength > 0 && xmpLength <= MetadataWriter.PngChunkMax)
        {
            total += 12L + XmpKeyword.Length + 5 + xmpLength;
        }

        return total;
    }

    /// <summary>在 IHDR 之后写 iCCP、eXIf、iTXt；返回新的写入位置。</summary>
    public static int Write(Span<byte> destination, int position, ImageMetadata metadata, out EncodeWarning warnings)
    {
        warnings = EncodeWarning.None;

        var icc = metadata.IccProfile;
        if (!icc.IsEmpty)
        {
            if (TryBuildIccp(icc.Span, out var payload))
            {
                position = WriteChunk(destination, position, Iccp, payload);
            }
            else
            {
                warnings |= EncodeWarning.IccTooLarge;
            }
        }

        var exif = MetadataWriter.NormalizeOrientation(metadata.Exif);
        if (!exif.IsEmpty)
        {
            if (exif.Length > MetadataWriter.PngChunkMax)
            {
                warnings |= EncodeWarning.ExifTooLarge;
            }
            else
            {
                position = WriteChunk(destination, position, Exif, exif.Span);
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
                position = WriteChunk(destination, position, Itxt, BuildItxt(xmp.Span));
            }
        }

        return position;
    }

    /// <summary>iCCP 载荷：profile 名 + 0 + 压缩方法 0 + zlib 流。</summary>
    private static bool TryBuildIccp(ReadOnlySpan<byte> profile, out byte[] payload)
    {
        payload = [];
        try
        {
            using var output = new MemoryStream();
            using (var zlib = new ZLibStream(output, CompressionLevel.Fastest, leaveOpen: true))
            {
                zlib.Write(profile);
            }

            var compressed = output.Length;
            if (compressed > MetadataWriter.PngChunkMax) return false;

            payload = new byte[IccName.Length + 2 + (int)compressed];
            IccName.CopyTo(payload);
            payload[IccName.Length] = 0; // 名终止
            payload[IccName.Length + 1] = 0; // 压缩方法 zlib
            output.ToArray().CopyTo(payload.AsSpan(IccName.Length + 2));
            return true;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    /// <summary>iTXt 载荷：keyword + 0 + 压缩标志 0 + 压缩方法 0 + 空语言 + 0 + 空翻译关键字 + 0 + XML。</summary>
    private static byte[] BuildItxt(ReadOnlySpan<byte> xmp)
    {
        var payload = new byte[XmpKeyword.Length + 5 + xmp.Length];
        XmpKeyword.CopyTo(payload);
        var offset = XmpKeyword.Length;
        payload[offset++] = 0; // keyword 终止
        payload[offset++] = 0; // 未压缩
        payload[offset++] = 0; // 压缩方法（未压缩时为 0）
        payload[offset++] = 0; // 语言标签为空
        payload[offset++] = 0; // 翻译关键字为空
        xmp.CopyTo(payload.AsSpan(offset));
        return payload;
    }

    private static int WriteChunk(Span<byte> destination, int position, uint type, ReadOnlySpan<byte> payload)
    {
        destination[position] = (byte)(payload.Length >> 24);
        destination[position + 1] = (byte)(payload.Length >> 16);
        destination[position + 2] = (byte)(payload.Length >> 8);
        destination[position + 3] = (byte)payload.Length;
        destination[position + 4] = (byte)(type >> 24);
        destination[position + 5] = (byte)(type >> 16);
        destination[position + 6] = (byte)(type >> 8);
        destination[position + 7] = (byte)type;
        payload.CopyTo(destination[(position + 8)..]);
        var crc = Crc32.Compute(destination.Slice(position + 4, 4 + payload.Length));
        var crcOffset = position + 8 + payload.Length;
        destination[crcOffset] = (byte)(crc >> 24);
        destination[crcOffset + 1] = (byte)(crc >> 16);
        destination[crcOffset + 2] = (byte)(crc >> 8);
        destination[crcOffset + 3] = (byte)crc;
        return crcOffset + 4;
    }
}
