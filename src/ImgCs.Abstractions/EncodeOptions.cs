namespace ImgCs;

/// <summary>JPEG 编码选项（基线、标准 Huffman 表）。</summary>
public readonly struct JpegEncodeOptions
{
    private readonly int _quality;

    public static JpegEncodeOptions Default => default;

    /// <summary>有损格式的质量，1 至 100，默认 85。</summary>
    public int Quality
    {
        get => _quality == 0 ? 85 : _quality;
        init => _quality = value;
    }

    /// <summary>色度采样形态，默认 4:2:0。</summary>
    public JpegSampling Sampling { get; init; }
}

/// <summary>JPEG 色度采样形态。</summary>
public enum JpegSampling : byte
{
    /// <summary>4:2:0：两方向各减半。</summary>
    Ycbcr420 = 0,

    /// <summary>4:2:2：仅水平减半。</summary>
    Ycbcr422 = 1,

    /// <summary>4:4:4：不降采样。</summary>
    Ycbcr444 = 2,

    /// <summary>灰度，只编码亮度通道。</summary>
    Grayscale = 3,
}

/// <summary>PNG 编码选项。</summary>
public readonly struct PngEncodeOptions
{
    public static PngEncodeOptions Default => default;

    /// <summary>输出色彩形态，默认按输入内容自动选择。</summary>
    public PngColorType ColorType { get; init; }
}

/// <summary>PNG 输出色彩形态。</summary>
public enum PngColorType : byte
{
    /// <summary>按输入是否含 alpha、是否为灰度自动选择最小可逆形态。</summary>
    Auto = 0,

    Grayscale = 1,

    Rgb = 2,

    Palette = 3,

    GrayAlpha = 4,

    Rgba = 5,
}

/// <summary>GIF 编码选项。调色板固定 256 色，量化算法见 ADR-GIF-QUANT。</summary>
public readonly struct GifEncodeOptions
{
    private readonly bool? _transparency;

    public static GifEncodeOptions Default => default;

    /// <summary>是否在产物中保留 alpha 透明（单透明索引）。默认保留。</summary>
    public bool Transparency
    {
        get => _transparency ?? true;
        init => _transparency = value;
    }
}

/// <summary>BMP 编码选项。</summary>
public readonly struct BmpEncodeOptions
{
    public static BmpEncodeOptions Default => default;

    /// <summary>强制 32 位输出（BGRA）。默认按输入是否含透明像素自动选择 24 或 32 位。</summary>
    public bool Force32Bit { get; init; }
}

/// <summary>TIFF 编码选项（只写条带）。</summary>
public readonly struct TiffEncodeOptions
{
    public static TiffEncodeOptions Default => default;

    /// <summary>是否使用 Deflate 压缩，默认不压缩。</summary>
    public bool UseDeflate { get; init; }
}

/// <summary>TGA 编码选项。</summary>
public readonly struct TgaEncodeOptions
{
    private readonly bool? _useRle;

    public static TgaEncodeOptions Default => default;

    /// <summary>是否使用 RLE（类型 10），默认开启；关闭时写类型 2。</summary>
    public bool UseRle
    {
        get => _useRle ?? true;
        init => _useRle = value;
    }
}

/// <summary>Netpbm 编码选项（P5 灰度 / P6 RGB 二进制）。</summary>
public readonly struct PbmEncodeOptions
{
    public static PbmEncodeOptions Default => default;

    /// <summary>是否写 ASCII 形态（P2/P3）。默认二进制（P5/P6）。</summary>
    public bool Ascii { get; init; }
}
