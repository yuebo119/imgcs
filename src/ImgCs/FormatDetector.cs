namespace ImgCs;

/// <summary>前缀字节 → 格式识别（FR-A-01）。不依赖扩展名，不读文件系统。门面之外的唯一识别入口。</summary>
internal static class FormatDetector
{
    /// <summary>
    /// 从前缀字节判定格式。无法识别返回 <see cref="ImageFormat.Unknown"/>。
    /// TGA 无固定魔数，按 ADR-007 登记的启发式判定，误判用例见 FormatDetectionTests。
    /// </summary>
    public static ImageFormat Detect(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 8 && data[..8].SequenceEqual(PngSignature)) return ImageFormat.Png;
        if (data.Length >= 4 && data[..4].SequenceEqual(ExrMagic)) return ImageFormat.Exr;
        if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF) return ImageFormat.Jpeg;
        if (data.Length >= 6 && (data[..6].SequenceEqual(Gif87a) || data[..6].SequenceEqual(Gif89a))) return ImageFormat.Gif;
        if (data.Length >= 12 && data[..4].SequenceEqual(RiffMagic) && data.Slice(8, 4).SequenceEqual(WebpMagic)) return ImageFormat.Webp;
        if (data.Length >= 12 && data[..4].SequenceEqual(RiffMagic) && data.Slice(8, 4).SequenceEqual(AniMagic)) return ImageFormat.Ani;
        if (LooksLikeIcon(data, out var iconFormat)) return iconFormat;
        if (data.Length >= 4 && data[..4].SequenceEqual(QoiMagic)) return ImageFormat.Qoi;
        if (data.Length >= 4 && (data[..4].SequenceEqual(TiffLittleEndian) || data[..4].SequenceEqual(TiffBigEndian) ||
            data[..4].SequenceEqual(BigTiffLittleEndian) || data[..4].SequenceEqual(BigTiffBigEndian))) return ImageFormat.Tiff;
        if (LooksLikeNetpbm(data)) return ImageFormat.Pbm;
        if (LooksLikeBmp(data)) return ImageFormat.Bmp;
        if (LooksLikeTga(data)) return ImageFormat.Tga;
        return ImageFormat.Unknown;
    }

    // 魔数用静态属性而不是 static readonly byte[]：ReadOnlySpan 的 collection expression
    // 与 u8 字面量编译为静态数据，无数组对象、无分配。
    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static ReadOnlySpan<byte> ExrMagic => [0x76, 0x2F, 0x31, 0x01];
    private static ReadOnlySpan<byte> Gif87a => "GIF87a"u8;
    private static ReadOnlySpan<byte> Gif89a => "GIF89a"u8;
    private static ReadOnlySpan<byte> RiffMagic => "RIFF"u8;
    private static ReadOnlySpan<byte> WebpMagic => "WEBP"u8;
    private static ReadOnlySpan<byte> AniMagic => "ACON"u8;
    private static ReadOnlySpan<byte> QoiMagic => "qoif"u8;
    private static ReadOnlySpan<byte> TiffLittleEndian => [0x49, 0x49, 0x2A, 0x00];
    private static ReadOnlySpan<byte> TiffBigEndian => [0x4D, 0x4D, 0x00, 0x2A];
    private static ReadOnlySpan<byte> BigTiffLittleEndian => [0x49, 0x49, 0x2B, 0x00];
    private static ReadOnlySpan<byte> BigTiffBigEndian => [0x4D, 0x4D, 0x00, 0x2B];

    /// <summary>
    /// ICO/CUR：保留字 0 + 类型 1/2 + 条目数非零。必须早于 TGA 启发式判定，
    /// 否则 00 00 01 00 前缀可能被 TGA 同形规则误判（ADR-007 已登记误判用例）。
    /// </summary>
    private static bool LooksLikeIcon(ReadOnlySpan<byte> data, out ImageFormat format)
    {
        format = ImageFormat.Unknown;
        if (data.Length < 6 || data[0] != 0 || data[1] != 0 || data[3] != 0)
        {
            return false;
        }

        var type = data[2];
        if (type is not (1 or 2))
        {
            return false;
        }

        var count = data[4] | data[5] << 8;
        if (count == 0)
        {
            return false;
        }

        format = type == 1 ? ImageFormat.Ico : ImageFormat.Cur;
        return true;
    }

    /// <summary>
    /// Netpbm：'P' + 1..6，随后必须是空白或注释符。只认头两字节会与文本文件冲突。
    /// </summary>
    private static bool LooksLikeNetpbm(ReadOnlySpan<byte> data)
    {
        if (data.Length < 3 || data[0] != (byte)'P') return false;
        var kind = data[1];
        if (kind < (byte)'1' || kind > (byte)'6') return false;
        return IsNetpbmSeparator(data[2]);
    }

    private static bool IsNetpbmSeparator(byte value) =>
        value is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)'#' or 0x0B or 0x0C;

    /// <summary>
    /// BMP：'BM' 加常见 DIB 头长度，要求宽高非零。「BM」两字节本身太弱，必须校验头部。
    /// </summary>
    private static bool LooksLikeBmp(ReadOnlySpan<byte> data)
    {
        if (data.Length < 26 || data[0] != (byte)'B' || data[1] != (byte)'M') return false;

        var dibSize = ReadInt32LittleEndian(data, 14);
        switch (dibSize)
        {
            case 12:
                // BITMAPCOREHEADER：16 位宽高
                return ReadUInt16LittleEndian(data, 18) != 0 && ReadUInt16LittleEndian(data, 20) != 0;
            case 40 or 52 or 56 or 64 or 108 or 124:
                return ReadInt32LittleEndian(data, 18) != 0 && ReadInt32LittleEndian(data, 22) != 0;
            default:
                return false;
        }
    }

    /// <summary>
    /// TGA 启发式（ADR-007）：颜色表类型、图像类型、位深、描述符四项同时成立。
    /// </summary>
    private static bool LooksLikeTga(ReadOnlySpan<byte> data)
    {
        if (data.Length < 18) return false;

        var colorMapType = data[1];
        if (colorMapType > 1) return false;

        var imageType = data[2];
        if (imageType is not (0 or 1 or 2 or 3 or 9 or 10 or 11 or 32 or 33)) return false;

        var pixelDepth = data[16];
        if (pixelDepth is not (8 or 15 or 16 or 24 or 32)) return false;

        var width = ReadUInt16LittleEndian(data, 12);
        var height = ReadUInt16LittleEndian(data, 14);
        if (width == 0 || height == 0) return false;

        var descriptor = data[17];
        if ((descriptor & 0xC0) != 0) return false; // 保留位必须为 0
        if ((descriptor & 0x0F) > 8) return false; // 属性位不超过 8

        return true;
    }

    private static int ReadInt32LittleEndian(ReadOnlySpan<byte> data, int offset) =>
        data[offset] | data[offset + 1] << 8 | data[offset + 2] << 16 | data[offset + 3] << 24;

    private static int ReadUInt16LittleEndian(ReadOnlySpan<byte> data, int offset) =>
        data[offset] | data[offset + 1] << 8;
}
