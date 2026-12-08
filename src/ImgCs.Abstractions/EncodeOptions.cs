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
