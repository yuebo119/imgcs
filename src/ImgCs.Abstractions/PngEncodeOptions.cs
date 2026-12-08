namespace ImgCs;

/// <summary>PNG 编码选项。</summary>
public readonly struct PngEncodeOptions
{
    private readonly int _paletteColors;

    /// <summary>默认选项（等价于 <c>default</c>）：色彩形态自动、标准压缩档、关闭有损调色板、位深自动。</summary>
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

    /// <summary>
    /// 要写回的元数据（ADR-035，对应 IR-02）。默认 <see cref="ImageMetadata.Empty"/>：
    /// 不写任何元数据块，产物与不带本选项时逐字节一致。
    /// </summary>
    public ImageMetadata Metadata { get; init; }

    private readonly MetadataPolicy? _metadataPolicy;

    /// <summary>元数据写回策略，默认 <see cref="ImgCs.MetadataPolicy.KeepAll"/>；未定义枚举值在 init 抛。</summary>
    public MetadataPolicy MetadataPolicy
    {
        get => _metadataPolicy ?? ImgCs.MetadataPolicy.KeepAll;
        init
        {
            OptionGuard.Defined(value, nameof(MetadataPolicy));
            _metadataPolicy = value;
        }
    }

    private readonly byte? _bitDepth;

    /// <summary>
    /// 输出位深（ADR-035，对应 IR-11 与 IR-12）：0 自动（默认，按源布局选择 8 或 16）、8 强制、16 强制。
    /// 强制 16 时源必须是 16 位布局，否则入口返回 <see cref="EncodeError.InvalidArgument"/>；
    /// 强制 8 时 16 位源按 <c>(v + 128) / 257</c> 降位。其它取值在 init 抛。
    /// </summary>
    public byte BitDepth
    {
        get => _bitDepth ?? 0;
        init
        {
            if (value is not (0 or 8 or 16))
                throw new ArgumentOutOfRangeException(nameof(value), "BitDepth 只支持 0（自动）、8 或 16");
            _bitDepth = value;
        }
    }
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
