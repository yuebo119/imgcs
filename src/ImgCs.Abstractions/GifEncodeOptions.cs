namespace ImgCs;

/// <summary>GIF 编码选项。调色板按 <see cref="PaletteColors"/> 量化，量化算法见 ADR-GIF-QUANT。</summary>
public readonly struct GifEncodeOptions
{
    private readonly bool? _transparency;

    /// <summary>默认选项（等价于 <c>default</c>）：保留透明、256 色、不抖动。</summary>
    public static GifEncodeOptions Default => default;

    /// <summary>是否在产物中保留 alpha 透明（单透明索引）。默认保留。</summary>
    public bool Transparency
    {
        get => _transparency ?? true;
        init => _transparency = value;
    }

    private readonly int? _paletteColors;

    /// <summary>
    /// 调色板颜色数（ADR-035，对应 IR-17），范围 2 至 256，默认 256。
    /// 产物按 2 的幂向上取整（32、64、128、256）；超出范围在 init 抛。
    /// </summary>
    public int PaletteColors
    {
        get => _paletteColors ?? 256;
        init
        {
            if (value is < 2 or > 256)
                throw new ArgumentOutOfRangeException(nameof(value), "PaletteColors 范围 2 至 256");
            _paletteColors = value;
        }
    }

    /// <summary>是否在量化时使用抖动，默认关闭。</summary>
    public bool Dither { get; init; }
}
