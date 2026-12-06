namespace ImgCs;

/// <summary>选项值的 init 校验（ADR-027 三层规则）：单字段值域与枚举未定义值在构造时抛。</summary>
internal static class OptionGuard
{
    /// <summary>枚举必须是已定义值；未定义值属编程错误。</summary>
    public static void Defined<T>(T value, string name) where T : struct, Enum
    {
        if (!Enum.IsDefined(value))
        {
            throw new ArgumentOutOfRangeException(name, $"{name} 不是已定义的枚举值。");
        }
    }
}

/// <summary>CUR 编码选项：热点坐标，默认左上角。</summary>
public readonly struct CurEncodeOptions
{
    /// <summary>默认选项（等价于 <c>default</c>）：热点在左上角。</summary>
    public static CurEncodeOptions Default => default;

    /// <summary>热点 X 坐标，必须在 [0, width) 内。</summary>
    public int HotspotX { get; init; }

    /// <summary>热点 Y 坐标，必须在 [0, height) 内。</summary>
    public int HotspotY { get; init; }
}

/// <summary>JPEG 编码选项（基线、标准 Huffman 表）。</summary>
public readonly struct JpegEncodeOptions
{
    private readonly int? _quality;

    /// <summary>默认选项（等价于 <c>default</c>）：质量 85、4:2:0 采样。</summary>
    public static JpegEncodeOptions Default => default;

    /// <summary>有损格式的质量，1 至 100，默认 85。超出范围在 init 抛 <see cref="ArgumentOutOfRangeException"/>。</summary>
    public int Quality
    {
        get => _quality ?? 85;
        init
        {
            if (value is < 1 or > 100)
                throw new ArgumentOutOfRangeException(nameof(value), "Quality 范围 1 至 100");
            _quality = value;
        }
    }

    private readonly JpegSampling? _sampling;

    /// <summary>色度采样形态，默认 4:2:0；未定义的枚举值在 init 抛 <see cref="ArgumentOutOfRangeException"/>。</summary>
    public JpegSampling Sampling
    {
        get => _sampling ?? JpegSampling.Ycbcr420;
        init
        {
            OptionGuard.Defined(value, nameof(Sampling));
            _sampling = value;
        }
    }
}

/// <summary>
/// JPEG 色度采样形态。取值是「输出形态」而非单维采样率：<see cref="Grayscale"/> 只编码亮度通道，
/// 与三个 YCbCr 采样档同列；选中它时其它采样档不参与。
/// </summary>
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
    private readonly int _paletteColors;

    /// <summary>默认选项（等价于 <c>default</c>）：色彩形态自动、标准压缩档、关闭有损调色板。</summary>
    public static PngEncodeOptions Default => default;

    private readonly PngColorType? _colorType;
    private readonly PngCompressionLevel? _compressionLevel;

    /// <summary>输出色彩形态，默认按输入内容自动选择；未定义的枚举值在 init 抛。</summary>
    public PngColorType ColorType
    {
        get => _colorType ?? PngColorType.Auto;
        init
        {
            OptionGuard.Defined(value, nameof(ColorType));
            _colorType = value;
        }
    }

    /// <summary>压缩档位，默认沿用项目标准档；Best 只在显式请求时启用。未定义的枚举值在 init 抛。</summary>
    public PngCompressionLevel CompressionLevel
    {
        get => _compressionLevel ?? PngCompressionLevel.Default;
        init
        {
            OptionGuard.Defined(value, nameof(CompressionLevel));
            _compressionLevel = value;
        }
    }

    /// <summary>
    /// 有损调色板颜色数，0 表示关闭（默认）。2 至 256 时用 Wu 量化生成调色板并输出索引色，
    /// 仅支持全不透明输入（ADR-016）。超出 {0, 2..256} 在 init 抛 <see cref="ArgumentOutOfRangeException"/>。
    /// </summary>
    public int PaletteColors
    {
        get => _paletteColors;
        init
        {
            if (value != 0 && value is < 2 or > 256)
                throw new ArgumentOutOfRangeException(nameof(value), "PaletteColors 只支持 0（关闭）或 2 至 256");
            _paletteColors = value;
        }
    }

    /// <summary>有损调色板是否启用 Floyd-Steinberg 抖动，默认关闭。</summary>
    public bool Dither { get; init; }
}

/// <summary>PNG 压缩档位。命名区别于 TiffCompression / ExrCompression：这里选的是强度，不是算法。</summary>
public enum PngCompressionLevel : byte
{
    /// <summary>标准档（与现有基准键一致）。</summary>
    Default = 0,

    /// <summary>最高压缩档，体积优先、耗时更高。</summary>
    Best = 1,
}

/// <summary>PNG 输出色彩形态。</summary>
public enum PngColorType : byte
{
    /// <summary>按输入是否含 alpha、是否为灰度自动选择最小可逆形态。</summary>
    Auto = 0,

    /// <summary>灰度 8 位（color type 0）。</summary>
    Grayscale = 1,

    /// <summary>RGB 8 位（color type 2）。</summary>
    Rgb = 2,

    /// <summary>索引色（color type 3），需配合 <see cref="PngEncodeOptions.PaletteColors"/>。</summary>
    Palette = 3,

    /// <summary>灰度 + alpha（color type 4）。</summary>
    GrayAlpha = 4,

    /// <summary>RGBA 8 位（color type 6）。</summary>
    Rgba = 5,
}

/// <summary>GIF 编码选项。调色板固定 256 色，量化算法见 ADR-GIF-QUANT。</summary>
public readonly struct GifEncodeOptions
{
    private readonly bool? _transparency;

    /// <summary>默认选项（等价于 <c>default</c>）：保留透明。</summary>
    public static GifEncodeOptions Default => default;

    /// <summary>是否在产物中保留 alpha 透明（单透明索引）。默认保留。</summary>
    public bool Transparency
    {
        get => _transparency ?? true;
        init => _transparency = value;
    }
}

/// <summary>GIF 动画编码选项（ADR-030）。</summary>
public readonly struct GifAnimationEncodeOptions
{
    private readonly int? _loopCount;

    /// <summary>默认选项（等价于 <c>default</c>）：无限循环。</summary>
    public static GifAnimationEncodeOptions Default => default;

    /// <summary>循环次数：0 表示无限循环（默认），1 至 65535 为有限次。超出范围在 init 抛。</summary>
    public int LoopCount
    {
        get => _loopCount ?? 0;
        init
        {
            if (value is < 0 or > 65535)
                throw new ArgumentOutOfRangeException(nameof(value), "LoopCount 范围 0 至 65535");
            _loopCount = value;
        }
    }
}

/// <summary>BMP 编码选项。</summary>
public readonly struct BmpEncodeOptions
{
    /// <summary>默认选项（等价于 <c>default</c>）：按输入内容自动选 24 或 32 位。</summary>
    public static BmpEncodeOptions Default => default;

    /// <summary>强制 32 位输出（BGRA）。默认按输入是否含透明像素自动选择 24 或 32 位。</summary>
    public bool Force32Bit { get; init; }
}

/// <summary>TIFF 编码选项（条带；可选平铺）。</summary>
public readonly struct TiffEncodeOptions
{
    private readonly int? _tileWidth;

    /// <summary>默认选项（等价于 <c>default</c>）：不压缩、条带布局、平铺边长 256。</summary>
    public static TiffEncodeOptions Default => default;

    private readonly TiffCompression? _compression;

    /// <summary>压缩方式，默认不压缩；未定义的枚举值在 init 抛。Lzw 为已定义值但编码器不支持，入口返回 UnsupportedFeature。</summary>
    public TiffCompression Compression
    {
        get => _compression ?? TiffCompression.None;
        init
        {
            OptionGuard.Defined(value, nameof(Compression));
            _compression = value;
        }
    }

    /// <summary>是否按平铺布局写出（tag 322/323/324/325），默认条带。</summary>
    public bool Tiling { get; init; }

    /// <summary>平铺边长，16 的倍数，范围 16 至 256，默认 256。超出范围在 init 抛 <see cref="ArgumentOutOfRangeException"/>。</summary>
    public int TileWidth
    {
        get => _tileWidth ?? 256;
        init
        {
            if (value is < 16 or > 256 || value % 16 != 0)
                throw new ArgumentOutOfRangeException(nameof(value), "TileWidth 只支持 16 至 256 的 16 倍数");
            _tileWidth = value;
        }
    }
}

/// <summary>TIFF 浮点编码选项（条带，SampleFormat=IEEEFP、32 位）。</summary>
public readonly struct TiffFloatEncodeOptions
{
    /// <summary>默认选项（等价于 <c>default</c>）：不压缩。</summary>
    public static TiffFloatEncodeOptions Default => default;

    private readonly TiffCompression? _compression;

    /// <summary>压缩方式，默认不压缩；仅支持 None 与 Deflate（Lzw 在入口返回 UnsupportedFeature）。未定义的枚举值在 init 抛。</summary>
    public TiffCompression Compression
    {
        get => _compression ?? TiffCompression.None;
        init
        {
            OptionGuard.Defined(value, nameof(Compression));
            _compression = value;
        }
    }
}

/// <summary>TIFF 编码压缩方式。</summary>
public enum TiffCompression : byte
{
    /// <summary>不压缩（tag 259 = 1）。</summary>
    None = 0,

    /// <summary>Deflate（tag 259 = 8 / 32946）。</summary>
    Deflate = 1,

    /// <summary>LZW（tag 259 = 5）。</summary>
    Lzw = 2,
}

/// <summary>
/// WebP 有损编码选项。产品能力按 ADR-026 于 2026-12-06 公开：
/// 体积与 PSNR 判据未达标，质量/体积低于参考实现，调用方按需选型。
/// </summary>
public readonly struct WebpLossyEncodeOptions
{
    private readonly int? _quality;

    /// <summary>默认选项（等价于 <c>default</c>）：质量 75。</summary>
    public static WebpLossyEncodeOptions Default => default;

    /// <summary>质量 0 至 100，默认 75。超出范围在 init 抛 <see cref="ArgumentOutOfRangeException"/>。</summary>
    public int Quality
    {
        get => _quality ?? 75;
        init
        {
            if (value is < 0 or > 100)
                throw new ArgumentOutOfRangeException(nameof(value), "Quality 范围 0 至 100");
            _quality = value;
        }
    }
}

/// <summary>EXR 编码选项。</summary>
public readonly struct ExrEncodeOptions
{
    private readonly ExrPixelType? _pixelType;
    private readonly ExrCompression? _compression;

    /// <summary>默认选项（等价于 <c>default</c>）：HALF 通道、ZIPS 压缩。</summary>
    public static ExrEncodeOptions Default => default;

    /// <summary>通道像素类型，默认 HALF；未定义的枚举值在 init 抛。</summary>
    public ExrPixelType PixelType
    {
        get => _pixelType ?? ExrPixelType.Half;
        init
        {
            OptionGuard.Defined(value, nameof(PixelType));
            _pixelType = value;
        }
    }

    /// <summary>扫描线块压缩方式，默认 ZIPS；未定义的枚举值在 init 抛。</summary>
    public ExrCompression Compression
    {
        get => _compression ?? ExrCompression.Zips;
        init
        {
            OptionGuard.Defined(value, nameof(Compression));
            _compression = value;
        }
    }
}

/// <summary>EXR 通道像素类型。</summary>
public enum ExrPixelType : byte
{
    /// <summary>16 位半精度浮点（HALF）。</summary>
    Half = 0,

    /// <summary>32 位单精度浮点（FLOAT）。</summary>
    Float = 1,
}

/// <summary>EXR 扫描线块压缩方式。</summary>
public enum ExrCompression : byte
{
    /// <summary>不压缩。</summary>
    None = 0,

    /// <summary>RLE。</summary>
    Rle = 1,

    /// <summary>ZIPS：每扫描线一块，Deflate。</summary>
    Zips = 2,

    /// <summary>ZIP：16 条扫描线一块，Deflate。</summary>
    Zip = 3,
}

/// <summary>TGA 编码选项。</summary>
public readonly struct TgaEncodeOptions
{
    private readonly bool? _useRle;

    /// <summary>默认选项（等价于 <c>default</c>）：开启 RLE。</summary>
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
    /// <summary>默认选项（等价于 <c>default</c>）：二进制 P5/P6。</summary>
    public static PbmEncodeOptions Default => default;

    /// <summary>是否写 ASCII 形态（P2/P3）。默认二进制（P5/P6）。</summary>
    public bool Ascii { get; init; }
}
