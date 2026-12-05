namespace ImgCs.Imaging;

/// <summary>
/// 可恢复失败原因。参数非法、目标不足与超限一律返回 false 并写本枚举。
/// 通用概念与 DecodeError、EncodeError 取同一数值（ADR-024）。
/// </summary>
public enum ProcessingError : byte
{
    /// <summary>成功，无错误。</summary>
    None = 0,

    /// <summary>当前版本不支持的操作。</summary>
    UnsupportedFeature = 4,

    /// <summary>尺寸超过处理层上限。</summary>
    DimensionTooLarge = 5,

    /// <summary>目标缓冲不足。</summary>
    DestinationTooSmall = 6,

    /// <summary>宽高、步长、裁剪矩形或旋转角度非法。</summary>
    InvalidArgument = 8,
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

    /// <summary>双三次（Catmull-Rom），锐度与振铃折中。</summary>
    Bicubic = 3,

    /// <summary>Lanczos2，比 Lanczos3 更收敛、振铃更少。</summary>
    Lanczos2 = 4,
}

/// <summary>亮度调整，百分比 -100 至 100，正值变亮。</summary>
public readonly struct BrightnessOptions
{
    /// <summary>默认选项（等价于 <c>default</c>）：不改变亮度。</summary>
    public static BrightnessOptions Default => default;

    /// <summary>改变量百分比，范围 -100 至 100。</summary>
    public int Percent { get; init; }
}

/// <summary>对比度调整，百分比 -100 至 100，正值增强对比。</summary>
public readonly struct ContrastOptions
{
    /// <summary>默认选项（等价于 <c>default</c>）：不改变对比度。</summary>
    public static ContrastOptions Default => default;

    /// <summary>改变量百分比，范围 -100 至 100。</summary>
    public int Percent { get; init; }
}

/// <summary>饱和度调整，百分比 -100 至 100，负值趋向灰度。</summary>
public readonly struct SaturationOptions
{
    /// <summary>默认选项（等价于 <c>default</c>）：不改变饱和度。</summary>
    public static SaturationOptions Default => default;

    /// <summary>改变量百分比，范围 -100 至 100。</summary>
    public int Percent { get; init; }
}

/// <summary>Gamma 校正。值大于 1 提亮暗部，小于 1 压暗。</summary>
public readonly struct GammaOptions
{
    private readonly double? _gamma;

    /// <summary>默认选项（等价于 <c>default</c>）：gamma = 1，不做校正。</summary>
    public static GammaOptions Default => default;

    /// <summary>Gamma 值，范围 0.1 至 10，默认 1（不变）。</summary>
    public double Gamma
    {
        get => _gamma ?? 1.0;
        init => _gamma = value;
    }
}

/// <summary>色相旋转，单位度，范围 -180 至 180，默认 0（不变）。</summary>
public readonly struct HueOptions
{
    /// <summary>默认选项（等价于 <c>default</c>）：不旋转色相。</summary>
    public static HueOptions Default => default;

    /// <summary>旋转角度，正值向长波方向（红→黄→绿）。</summary>
    public double Degrees { get; init; }
}

/// <summary>三通道独立增益，各 -100 至 100，默认 0（不变）。</summary>
public readonly struct ColorBalanceOptions
{
    /// <summary>默认选项（等价于 <c>default</c>）：三通道增益均为 0。</summary>
    public static ColorBalanceOptions Default => default;

    /// <summary>红通道增益百分比。</summary>
    public int Red { get; init; }

    /// <summary>绿通道增益百分比。</summary>
    public int Green { get; init; }

    /// <summary>蓝通道增益百分比。</summary>
    public int Blue { get; init; }
}

/// <summary>着色：给灰度图上色，色相 -360 至 360，饱和度 0 至 1。</summary>
public readonly struct ColorizeOptions
{
    private readonly double? _saturation;

    /// <summary>默认选项（等价于 <c>default</c>）：色相 0、饱和度 1。</summary>
    public static ColorizeOptions Default => default;

    /// <summary>目标色相，单位度。</summary>
    public double Hue { get; init; }

    /// <summary>目标饱和度，范围 0 至 1，默认 1（全饱和）。</summary>
    public double Saturation
    {
        get => _saturation ?? 1.0;
        init => _saturation = value;
    }
}

/// <summary>不透明度，百分比 0 至 100，默认 100（不变）。</summary>
public readonly struct OpacityOptions
{
    private readonly int? _percent;

    /// <summary>默认选项（等价于 <c>default</c>）：不透明度 100。</summary>
    public static OpacityOptions Default => default;

    /// <summary>目标不透明度百分比，0 全透明，100 保持原值。</summary>
    public int Percent
    {
        get => _percent ?? 100;
        init => _percent = value;
    }
}

/// <summary>S 曲线：contrast 控制陡度，midpoint 控制拐点位置。</summary>
public readonly struct SigmoidOptions
{
    private readonly double? _contrast;
    private readonly double? _midpoint;

    /// <summary>默认选项（等价于 <c>default</c>）：陡度 5、拐点 0.5。</summary>
    public static SigmoidOptions Default => default;

    /// <summary>曲线陡度，范围 0.1 至 20，默认 5。</summary>
    public double Contrast
    {
        get => _contrast ?? 5.0;
        init => _contrast = value;
    }

    /// <summary>拐点位置，范围 0 至 1，默认 0.5（中灰）。</summary>
    public double Midpoint
    {
        get => _midpoint ?? 0.5;
        init => _midpoint = value;
    }
}

/// <summary>高斯模糊：sigma 越大越模糊，范围 0.1 至 50。</summary>
public readonly struct GaussianBlurOptions
{
    private readonly double? _sigma;

    /// <summary>默认选项（等价于 <c>default</c>）：sigma 1.5。</summary>
    public static GaussianBlurOptions Default => default;

    /// <summary>高斯标准差，范围 0.1 至 50，默认 1.5。</summary>
    public double Sigma
    {
        get => _sigma ?? 1.5;
        init => _sigma = value;
    }
}

/// <summary>反锐化掩模：amount 控制锐化强度，threshold 抑制低反差区域的噪声放大。</summary>
public readonly struct UnsharpMaskOptions
{
    private readonly double? _sigma;
    private readonly int? _amount;
    private readonly int? _threshold;

    /// <summary>默认选项（等价于 <c>default</c>）：sigma 1.5、强度 100、阈值 0。</summary>
    public static UnsharpMaskOptions Default => default;

    /// <summary>模糊半径的标准差，范围 0.1 至 50，默认 1.5。</summary>
    public double Sigma
    {
        get => _sigma ?? 1.5;
        init => _sigma = value;
    }

    /// <summary>锐化强度百分比，范围 0 至 500，默认 100。</summary>
    public int Amount
    {
        get => _amount ?? 100;
        init => _amount = value;
    }

    /// <summary>反差阈值 0 至 255，低于该值的差异不锐化，默认 0。</summary>
    public int Threshold
    {
        get => _threshold ?? 0;
        init => _threshold = value;
    }
}

/// <summary>像素化：块边长 1 至 256，1 为恒等。</summary>
public readonly struct PixelateOptions
{
    private readonly int? _blockSize;

    /// <summary>默认选项（等价于 <c>default</c>）：块边长 8。</summary>
    public static PixelateOptions Default => default;

    /// <summary>块边长（像素），范围 1 至 256，默认 8。</summary>
    public int BlockSize
    {
        get => _blockSize ?? 8;
        init => _blockSize = value;
    }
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

    /// <summary>默认选项（等价于 <c>default</c>）：Normal、不透明度 100。</summary>
    public static OverlayOptions Default => default;

    /// <summary>混合模式，默认 Normal。</summary>
    public BlendMode Mode { get; init; }

    /// <summary>上层不透明度百分比，范围 0 至 100，默认 100。</summary>
    public int Opacity
    {
        get => _opacity ?? 100;
        init => _opacity = value;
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

    /// <summary>默认选项（等价于 <c>default</c>）：Alpha 来源、强度 100。</summary>
    public static MaskOptions Default => default;

    /// <summary>遮罩取值来源，默认 Alpha。</summary>
    public MaskSource Source { get; init; }

    /// <summary>遮罩强度百分比，范围 0 至 100，默认 100。</summary>
    public int Opacity
    {
        get => _opacity ?? 100;
        init => _opacity = value;
    }
}
