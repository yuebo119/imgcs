namespace ImgCs;

/// <summary>
/// 编码选项基类。按格式暴露的选项是它的子类；门面在入口处把子类一次解析为内部只读 struct，
/// 热路径不再访问选项对象（ADR-007 决策 4）。
/// </summary>
/// <remarks>
/// 对象只承载参数，不承载状态；同一实例可被多次调用复用。属性均为 <c>init</c>，
/// 构造后不可变，避免调用间可观察语义（NFR-05）。
/// </remarks>
public class EncodeOptions
{
    /// <summary>有损格式的质量，1 至 100，默认 85。无损格式忽略该字段。</summary>
    public int Quality { get; init; } = 85;
}

/// <summary>JPEG 编码选项（基线、标准 Huffman 表）。</summary>
public sealed class JpegEncodeOptions : EncodeOptions
{
    /// <summary>色度采样形态，默认 4:2:0。</summary>
    public JpegSampling Sampling { get; init; } = JpegSampling.Ycbcr420;

    /// <summary>重启间隔（MCU 行数）。0 表示不写重启标记，默认 0。</summary>
    public int RestartInterval { get; init; }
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
public sealed class PngEncodeOptions : EncodeOptions
{
    /// <summary>输出色彩形态，默认按输入内容自动选择。</summary>
    public PngColorType ColorType { get; init; } = PngColorType.Auto;

    /// <summary>zlib 压缩级别 0 至 9，默认 6（与对照默认等价档，见 format-scope 第 6 节）。</summary>
    public int CompressionLevel { get; init; } = 6;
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
public sealed class GifEncodeOptions : EncodeOptions
{
    /// <summary>是否在产物中保留 alpha 透明（单透明索引）。默认保留。</summary>
    public bool Transparency { get; init; } = true;
}

/// <summary>BMP 编码选项。</summary>
public sealed class BmpEncodeOptions : EncodeOptions
{
    /// <summary>强制 32 位输出（BGRA）。默认按输入是否含透明像素自动选择 24 或 32 位。</summary>
    public bool Force32Bit { get; init; }
}

/// <summary>TIFF 编码选项（只写条带）。</summary>
public sealed class TiffEncodeOptions : EncodeOptions
{
    /// <summary>是否使用 Deflate 压缩，默认不压缩。</summary>
    public bool UseDeflate { get; init; }

    /// <summary>Deflate 级别 0 至 9，默认 6。</summary>
    public int DeflateLevel { get; init; } = 6;
}

/// <summary>WebP 编码选项（首版只支持无损）。</summary>
public sealed class WebpEncodeOptions : EncodeOptions
{
    /// <summary>VP8L effort 档位 0 至 6，默认 4（与对照默认等价档，见 format-scope 第 6 节）。</summary>
    public int Effort { get; init; } = 4;
}

/// <summary>QOI 编码选项。</summary>
public sealed class QoiEncodeOptions : EncodeOptions
{
}

/// <summary>TGA 编码选项。</summary>
public sealed class TgaEncodeOptions : EncodeOptions
{
    /// <summary>是否使用 RLE（类型 10），默认开启；关闭时写类型 2。</summary>
    public bool UseRle { get; init; } = true;
}

/// <summary>Netpbm 编码选项（P5 灰度 / P6 RGB 二进制）。</summary>
public sealed class PbmEncodeOptions : EncodeOptions
{
    /// <summary>是否写 ASCII 形态（P2/P3）。默认二进制（P5/P6）。</summary>
    public bool Ascii { get; init; }
}

/// <summary>
/// 尺寸上限（perf-budgets.md 第 1 节）：边长 ≤ 65535 且像素总数 ≤ 1 亿，两者同时生效。
/// </summary>
public static class ImageLimits
{
    /// <summary>单边最大像素数。</summary>
    public const int MaxEdge = 65535;

    /// <summary>单图最大像素总数。</summary>
    public const long MaxPixels = 100_000_000;

    /// <summary>尺寸是否在允许范围内。</summary>
    public static bool IsValid(int width, int height) =>
        width > 0 && height > 0 &&
        width <= MaxEdge && height <= MaxEdge &&
        (long)width * height <= MaxPixels;
}
