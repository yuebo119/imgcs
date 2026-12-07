namespace ImgCs;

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

/// <summary>APNG 帧序列编码选项（ADR-031）。</summary>
public readonly struct ApngEncodeOptions
{
    private readonly int? _loopCount;
    private readonly PngCompressionLevel? _compressionLevel;

    /// <summary>默认选项（等价于 <c>default</c>）：无限循环、标准压缩档。</summary>
    public static ApngEncodeOptions Default => default;

    /// <summary>循环次数：0 表示无限循环（默认），非负整数为有限次。负值在 init 抛。</summary>
    public int LoopCount
    {
        get => _loopCount ?? 0;
        init
        {
            if (value < 0)
                throw new ArgumentOutOfRangeException(nameof(value), "LoopCount 不能为负");
            _loopCount = value;
        }
    }

    /// <summary>压缩档位：默认 <see cref="PngCompressionLevel.Default"/>；未定义枚举值在 init 抛。</summary>
    public PngCompressionLevel CompressionLevel
    {
        get => _compressionLevel ?? PngCompressionLevel.Default;
        init
        {
            if (value is not (PngCompressionLevel.Default or PngCompressionLevel.Best))
                throw new ArgumentOutOfRangeException(nameof(value), "CompressionLevel 取值未定义");
            _compressionLevel = value;
        }
    }
}

/// <summary>动画 WebP 帧序列编码选项（ADR-031）。</summary>
public readonly struct WebpAnimationEncodeOptions
{
    private readonly int? _loopCount;
    private readonly int? _quality;

    /// <summary>默认选项（等价于 <c>default</c>）：无限循环、质量 75、有损。</summary>
    public static WebpAnimationEncodeOptions Default => default;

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

    /// <summary>有损质量 0 至 100，默认 75；<see cref="Lossless"/> 为 true 时不生效。</summary>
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

    /// <summary>true 时逐帧走 VP8L 无损编码，默认 false（逐帧 VP8 有损）。</summary>
    public bool Lossless { get; init; }
}
