namespace ImgCs.Imaging;

/// <summary>可恢复失败原因。参数非法、目标不足与超限一律返回 false 并写本枚举。</summary>
public enum ProcessingError : byte
{
    None = 0,

    /// <summary>宽高、步长、裁剪矩形或旋转角度非法。</summary>
    InvalidArgument = 1,

    /// <summary>目标缓冲不足。</summary>
    DestinationTooSmall = 2,

    /// <summary>尺寸超过处理层上限。</summary>
    DimensionTooLarge = 3,

    /// <summary>当前版本不支持的操作。</summary>
    UnsupportedFeature = 4,
}

/// <summary>重采样器。默认 Lanczos3。</summary>
public enum ResamplerKind : byte
{
    /// <summary>最近邻，适合像素画与图标。</summary>
    Nearest = 0,

    /// <summary>双线性，速度优先。</summary>
    Bilinear = 1,

    /// <summary>Lanczos3，质量默认。</summary>
    Lanczos3 = 2,
}

/// <summary>目标框语义。</summary>
public enum ResizeMode : byte
{
    /// <summary>等比缩放到框内，余量透明填充。</summary>
    Fit = 0,

    /// <summary>等比缩放填满框，居中裁剪。</summary>
    Fill = 1,

    /// <summary>居中裁出目标比例的最大矩形，不缩放。</summary>
    Crop = 2,

    /// <summary>等比缩放到框内后透明填充（与 Fit 同义，保留独立命名便于调用方表达意图）。</summary>
    Pad = 3,

    /// <summary>不保持比例，直接拉伸到目标两维。</summary>
    Stretch = 4,
}

/// <summary>缩放选项。</summary>
public readonly struct ResizeOptions
{
    private readonly ResamplerKind? _resampler;

    public static ResizeOptions Default => default;

    /// <summary>重采样器，默认 Lanczos3。</summary>
    public ResamplerKind Resampler
    {
        get => _resampler ?? ResamplerKind.Lanczos3;
        init => _resampler = value;
    }
}

/// <summary>旋转与翻转选项。</summary>
public readonly struct TransformOptions
{
    public static TransformOptions Default => default;

    /// <summary>顺时针旋转角度，只接受 0、90、180、270。</summary>
    public int RotateDegrees { get; init; }

    /// <summary>水平翻转（左右镜像）。</summary>
    public bool FlipHorizontal { get; init; }

    /// <summary>垂直翻转（上下镜像）。</summary>
    public bool FlipVertical { get; init; }
}

/// <summary>Pad 背景色，默认完全透明。</summary>
public readonly struct PadOptions
{
    public static PadOptions Default => default;

    public byte Red { get; init; }

    public byte Green { get; init; }

    public byte Blue { get; init; }

    public byte Alpha { get; init; }
}
