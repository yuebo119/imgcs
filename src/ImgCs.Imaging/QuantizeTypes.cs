namespace ImgCs.Imaging;

/// <summary>量化选项。</summary>
public readonly struct QuantizeOptions
{
    private readonly int? _maxColors;
    private readonly bool? _dither;

    public static QuantizeOptions Default => default;

    /// <summary>调色板最大颜色数，范围 2 至 256，默认 256。</summary>
    public int MaxColors
    {
        get => _maxColors ?? 256;
        init => _maxColors = value;
    }

    /// <summary>是否启用 Floyd-Steinberg 误差扩散抖动，默认关闭。</summary>
    public bool Dither
    {
        get => _dither ?? false;
        init => _dither = value;
    }
}

/// <summary>量化结果：调色板（RGB 三元组序列）与逐像素索引。</summary>
public readonly struct QuantizeResult
{
    public QuantizeResult(byte[] palette, byte[] indices, int colorCount)
    {
        Palette = palette;
        Indices = indices;
        ColorCount = colorCount;
    }

    /// <summary>调色板，每 3 字节一个颜色（R、G、B），长度为 ColorCount * 3。</summary>
    public byte[] Palette { get; }

    /// <summary>逐像素调色板索引，行优先，长度等于像素数。</summary>
    public byte[] Indices { get; }

    /// <summary>实际使用的颜色数。</summary>
    public int ColorCount { get; }
}
