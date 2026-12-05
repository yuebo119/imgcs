namespace ImgCs.Imaging;

// 错误枚举与合成类选项。逐像素滤镜的选项类型在 ImagingFilterTypes.cs（按职责分片）。

/// <summary>图像处理的错误分类（与 DecodeError/EncodeError 的通用概念同数值，ADR-024）。</summary>
public enum ProcessingError : byte
{
    /// <summary>成功。</summary>
    None = 0,

    /// <summary>能力边界：格式合法但不支持该操作。</summary>
    UnsupportedFeature = 4,

    /// <summary>尺寸超过限额。</summary>
    DimensionTooLarge = 5,

    /// <summary>目标缓冲不足。</summary>
    DestinationTooSmall = 6,

    /// <summary>参数非法（调用方可恢复）。</summary>
    InvalidArgument = 8,
}

/// <summary>重采样器类型。</summary>
public enum ResamplerKind : byte
{
    /// <summary>最近邻，最快。</summary>
    Nearest = 0,

    /// <summary>双线性，速度优先。</summary>
    Bilinear = 1,

    /// <summary>Lanczos3，质量默认。</summary>
    Lanczos3 = 2,

    /// <summary>双三次（Catmull-Rom），锐度与振铃折中。</summary>
    Bicubic = 3,

    /// <summary>Lanczos2，比 Lanczos3 更收敛、振铃更少。</summary>
    Lanczos2 = 4,
}

/// <summary>混合模式。</summary>
public enum BlendMode : byte
{
    /// <summary>直接覆盖（上层按不透明度参与）。</summary>
    Normal = 0,

    /// <summary>正片叠底：结果偏暗。</summary>
    Multiply = 1,

    /// <summary>滤色：结果偏亮。</summary>
    Screen = 2,

    /// <summary>叠加：暗部正片叠底、亮部滤色。</summary>
    Overlay = 3,
}

/// <summary>图层混合：模式 + 不透明度。</summary>
public readonly struct OverlayOptions
{
    private readonly int? _opacity;
    private readonly PixelFormat? _overlayFormat;

    /// <summary>默认选项（等价于 <c>default</c>）：Normal、不透明度 100。</summary>
    public static OverlayOptions Default => default;

    private readonly BlendMode? _mode;

    /// <summary>混合模式，默认 Normal；未定义的枚举值在 init 抛。</summary>
    public BlendMode Mode
    {
        get => _mode ?? BlendMode.Normal;
        init
        {
            OptionRange.Defined(value, nameof(Mode));
            _mode = value;
        }
    }

    /// <summary>
    /// 上层图的像素布局；未设置时与源图相同。只接受 Rgba32 与 Bgra32
    /// （合成内核按 4 字节通道处理），其余布局在入口返回 InvalidArgument（ADR-027）。
    /// </summary>
    public PixelFormat? OverlayFormat
    {
        get => _overlayFormat;
        init => _overlayFormat = value;
    }

    /// <summary>上层不透明度百分比，范围 0 至 100，默认 100；越界在 init 抛。</summary>
    public int Opacity
    {
        get => _opacity ?? 100;
        init
        {
            OptionRange.Int(value, 0, 100, nameof(Opacity));
            _opacity = value;
        }
    }
}

/// <summary>遮罩取值来源。</summary>
public enum MaskSource : byte
{
    /// <summary>用遮罩图的 alpha 通道。</summary>
    Alpha = 0,

    /// <summary>用遮罩图的 BT.601 亮度。</summary>
    Luminance = 1,
}

/// <summary>遮罩：按遮罩图的 alpha 或亮度混合两层。</summary>
public readonly struct MaskOptions
{
    private readonly int? _opacity;
    private readonly PixelFormat? _maskFormat;

    /// <summary>默认选项（等价于 <c>default</c>）：Alpha 来源、强度 100。</summary>
    public static MaskOptions Default => default;

    private readonly MaskSource? _source;

    /// <summary>遮罩取值来源，默认 Alpha；未定义的枚举值在 init 抛。</summary>
    public MaskSource Source
    {
        get => _source ?? MaskSource.Alpha;
        init
        {
            OptionRange.Defined(value, nameof(Source));
            _source = value;
        }
    }

    /// <summary>
    /// 遮罩图的像素布局；未设置时与源图相同。只接受 Rgba32 与 Bgra32，
    /// 其余布局（含 Gray8）在入口返回 InvalidArgument（ADR-027）。
    /// </summary>
    public PixelFormat? MaskFormat
    {
        get => _maskFormat;
        init => _maskFormat = value;
    }

    /// <summary>遮罩强度百分比，范围 0 至 100，默认 100；越界在 init 抛。</summary>
    public int Opacity
    {
        get => _opacity ?? 100;
        init
        {
            OptionRange.Int(value, 0, 100, nameof(Opacity));
            _opacity = value;
        }
    }
}
