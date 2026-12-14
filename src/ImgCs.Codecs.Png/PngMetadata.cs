// PNG 元数据块提取（ADR-018）：iCCP / eXIf / iTXt|tEXt|zTXt 中的 XMP。
// 独立于 PngParser 的块遍历，不参与解码热路径；只做提取，不做字段级解析。
using System.IO.Compression;
using ImgCs.Primitives.Metadata;

namespace ImgCs.Codecs.Png;

internal static class PngMetadata
{
    /// <summary>ICC profile 解压上限。超过即视为异常输入，返回失败而非无界分配。</summary>
    private const int MaxIccBytes = 4 * 1024 * 1024;

    private const uint Iccp = 0x69434350; // iCCP
    private const uint Exif = 0x65584966; // eXIf
    private const uint Itxt = 0x69545874; // iTXt
    private const uint Text = 0x74455874; // tEXt
    private const uint Ztxt = 0x7A545874; // zTXt

    private static ReadOnlySpan<byte> XmpKeyword => "XML:com.adobe.xmp"u8;

    /// <summary>只判定是否携带 iCCP（ADR-035，IR-03）：只扫块头，不解压 profile。</summary>
    public static bool HasIccProfile(ReadOnlySpan<byte> data)
    {
        if (data.Length < 8) return false;
        var position = 8;
        while (position + 12 <= data.Length)
        {
            var length = ReadUInt32(data, position);
            if (length > int.MaxValue || position + 12L + length > data.Length) break;
            var type = ReadUInt32(data, position + 4);
            if (type == Iccp) return true;
            if (type == 0x49454E44) break; // IEND
            position += 12 + (int)length;
        }

        return false;
    }

    /// <summary>
    /// 只读 Orientation 的轻量入口（ADR-035）：只扫 eXIf 块，不解压 iCCP、不解压 XMP，
    /// 也不产生分配。eXIf 可能位于 IDAT 之后，循环扫到 eXIf 或 IEND 为止。
    /// </summary>
    public static int ReadOrientation(ReadOnlySpan<byte> data)
    {
        if (data.Length < 8) return 1;
        var position = 8;
        while (position + 12 <= data.Length)
        {
            var length = ReadUInt32(data, position);
            if (length > int.MaxValue || position + 12L + length > data.Length) break;
            var type = ReadUInt32(data, position + 4);
            if (type == Exif)
            {
                return ExifReader.ReadOrientation(data.Slice(position + 8, (int)length));
            }

            if (type == 0x49454E44) break; // IEND
            position += 12 + (int)length;
        }

        return 1;
    }

    public static bool TryRead(ReadOnlyMemory<byte> data, out ImageMetadata metadata, out DecodeError error)
    {
        metadata = ImageMetadata.Empty;
        error = DecodeError.None;
        var span = data.Span;
        if (span.Length < 8) return true;

        ReadOnlyMemory<byte> icc = default;
        ReadOnlyMemory<byte> exif = default;
        ReadOnlyMemory<byte> xmp = default;
        var orientation = 1;

        var position = 8;
        while (position + 12 <= span.Length)
        {
            var length = ReadUInt32(span, position);
            if (length > int.MaxValue || position + 12L + length > span.Length) break;
            var len = (int)length;
            var type = ReadUInt32(span, position + 4);
            var payloadStart = position + 8;

            switch (type)
            {
                case Iccp:
                    if (TryReadIccp(span.Slice(payloadStart, len), out var profile)) icc = profile;
                    break;

                case Exif:
                    if (len > 0)
                    {
                        exif = data.Slice(payloadStart, len);
                        orientation = ExifReader.ReadOrientation(span.Slice(payloadStart, len));
                    }

                    break;

                case Itxt:
                case Text:
                case Ztxt:
                    if (xmp.IsEmpty && TryReadXmp(span.Slice(payloadStart, len), type, out var xmpPayload))
                    {
                        xmp = xmpPayload;
                    }

                    break;
            }

            if (type == 0x49454E44) break; // IEND
            position += 12 + len;
        }

        metadata = new ImageMetadata(icc, exif, xmp, orientation);
        return true;
    }

    /// <summary>
    /// iCCP 载荷：profile 名（1..79 字节 + 0）+ 压缩方法（0 = zlib）+ 压缩流。
    /// 解压结果必须引用独立数组，无法切片输入。
    /// </summary>
    private static bool TryReadIccp(ReadOnlySpan<byte> payload, out ReadOnlyMemory<byte> profile)
    {
        profile = default;
        var nameEnd = payload.IndexOf((byte)0);
        if (nameEnd < 1 || nameEnd + 2 > payload.Length) return false;
        if (payload[nameEnd + 1] != 0) return false; // 只支持 zlib 压缩方法

        var compressed = payload[(nameEnd + 2)..];
        try
        {
            using var input = new MemoryStream(compressed.ToArray(), writable: false);
            using var zlib = new ZLibStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            var buffer = new byte[16384];
            int read;
            while ((read = zlib.Read(buffer, 0, buffer.Length)) > 0)
            {
                if (output.Length + read > MaxIccBytes) return false;
                output.Write(buffer, 0, read);
            }

            profile = output.ToArray();
            return !profile.IsEmpty;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    private static bool TryReadXmp(ReadOnlySpan<byte> payload, uint type, out ReadOnlyMemory<byte> xmp)
    {
        xmp = default;
        var keywordEnd = payload.IndexOf((byte)0);
        if (keywordEnd < 0) return false;
        if (!payload[..keywordEnd].SequenceEqual(XmpKeyword)) return false;

        var rest = payload[(keywordEnd + 1)..];
        if (type == Text)
        {
            // tEXt：keyword + 0 + 原始文本
            xmp = rest.ToArray();
            return true;
        }

        if (type == Ztxt)
        {
            // zTXt：keyword + 0 + 压缩方法(1) + 压缩流
            if (rest.Length < 2 || rest[0] != 0) return false;
            return TryInflateToArray(rest[1..], out xmp);
        }

        // iTXt：keyword + 0 + 压缩标志(1) + 压缩方法(1) + 语言标签 + 0 + 翻译关键字 + 0 + 文本
        if (rest.Length < 2) return false;
        var compressed = rest[0] != 0;
        if (rest[1] != 0) return false;
        var cursor = 2;
        var langEnd = rest[cursor..].IndexOf((byte)0);
        if (langEnd < 0) return false;
        cursor += langEnd + 1;
        var translatedEnd = rest[cursor..].IndexOf((byte)0);
        if (translatedEnd < 0) return false;
        cursor += translatedEnd + 1;

        var text = rest[cursor..];
        if (!compressed)
        {
            xmp = text.ToArray();
            return true;
        }

        return TryInflateToArray(text, out xmp);
    }

    private static bool TryInflateToArray(ReadOnlySpan<byte> compressed, out ReadOnlyMemory<byte> result)
    {
        result = default;
        try
        {
            using var input = new MemoryStream(compressed.ToArray(), writable: false);
            using var zlib = new ZLibStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            // 审计修复（2026-12-14）：原 CopyTo(output) 先无界膨胀、事后才查上限，畸形容器可
            // 让几十字节膨胀到 GB 级驻留。改为与 iCCP 同口径的分块读，超限立即停并拒绝。
            var buffer = new byte[16384];
            int read;
            while ((read = zlib.Read(buffer, 0, buffer.Length)) > 0)
            {
                if (output.Length + read > MaxIccBytes) return false;
                output.Write(buffer, 0, read);
            }

            result = output.ToArray();
            return true;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    private static uint ReadUInt32(ReadOnlySpan<byte> data, int offset) =>
        ((uint)data[offset] << 24) | ((uint)data[offset + 1] << 16) | ((uint)data[offset + 2] << 8) | data[offset + 3];
}
