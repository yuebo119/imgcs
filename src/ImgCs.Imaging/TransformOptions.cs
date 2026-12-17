namespace ImgCs.Imaging;

// 几何变换类选项（目标框语义、缩放、旋转翻转、任意角度旋转、仿射、Pad 背景色）。
// 从 ImagingTypes.cs 拆出：原文件在补齐 XML 文档后超出 file-size 基线（只许收敛），
// 按职责分片使各文件回到上限内（ADR-022 决策 4）。

/// <summary>目标框语义。</summary>
public enum ResizeMode : byte
{
    /// <summary>等比缩放到框内，余量透明填充。</summary>
    Fit = 0,

    /// <summary>等比缩放填满框，居中裁剪。</summary>
    Fill = 1,

    /// <summary>居中裁出目标比例的最大矩形，不缩放。</summary>
    Crop = 2,

    /// <summary>不保持比例，直接拉伸到目标两维。</summary>
    Stretch = 3,
}

/// <summary>缩放选项。</summary>
public readonly struct ResizeOptions
{
    private readonly ResamplerKind? _resampler;

    /// <summary>默认选项（等价于 <c>default</c>）：Lanczos3。</summary>
    public static ResizeOptions Default => default;

    /// <summary>重采样器，默认 Lanczos3；未定义的枚举值在 init 抛。</summary>
    public ResamplerKind Resampler
    {
        get => _resampler ?? ResamplerKind.Lanczos3;
        init
        {
            OptionRange.Defined(value, nameof(Resampler));
            _resampler = value;
        }
    }

    /// <summary>
    /// 是否按 alpha 预乘后重采样、再反预乘（ADR-035，对应 IR-04）。默认 false（非预乘直通），
    /// 透明图缩放的产物与现状逐字节一致；开启后透明边缘不再渗入背景色，全透明像素的颜色分量归零。
    /// 预乘会改变半透明像素的 RGB，源数据本身非预乘（如按 Rgb24/RGBA 直接读入的图）应保持 false。
    /// </summary>
    public bool PremultiplyAlpha { get; init; }
}

/// <summary>旋转与翻转选项。</summary>
public readonly struct TransformOptions
{
    /// <summary>默认选项（等价于 <c>default</c>）：不旋转、不翻转。</summary>
    public static TransformOptions Default => default;

    private readonly int? _rotateDegrees;

    /// <summary>顺时针旋转角度，只接受 0、90、180、270；其它值在 init 抛。</summary>
    public int RotateDegrees
    {
        get => _rotateDegrees ?? 0;
        init
        {
            if (value is not (0 or 90 or 180 or 270))
            {
                throw new ArgumentOutOfRangeException(nameof(RotateDegrees), "RotateDegrees 只接受 0、90、180、270");
            }

            _rotateDegrees = value;
        }
    }

    /// <summary>水平翻转（左右镜像）。</summary>
    public bool FlipHorizontal { get; init; }

    /// <summary>垂直翻转（上下镜像）。</summary>
    public bool FlipVertical { get; init; }
}

/// <summary>任意角度旋转选项（顺时针为正，输出画布为旋转后外接框）。</summary>
public readonly struct RotateOptions
{
    private readonly double? _angle;
    private readonly ResamplerKind? _resampler;

    /// <summary>默认选项（等价于 <c>default</c>）：0 度、Bilinear。</summary>
    public static RotateOptions Default => default;

    /// <summary>顺时针角度，单位度，范围 -360 至 360（含端点），默认 0；越界在 init 抛。</summary>
    public double AngleDegrees
    {
        get => _angle ?? 0;
        init
        {
            OptionRange.Double(value, -360, 360, nameof(AngleDegrees));
            _angle = value;
        }
    }

    /// <summary>采样器，支持 Nearest 与 Bilinear，默认 Bilinear；未定义的枚举值在 init 抛。</summary>
    public ResamplerKind Resampler
    {
        get => _resampler ?? ResamplerKind.Bilinear;
        init
        {
            OptionRange.Defined(value, nameof(Resampler));
            _resampler = value;
        }
    }
}

/// <summary>
/// 仿射变换选项。前向映射 x' = M11*x + M12*y + OffsetX，y' = M21*x + M22*y + OffsetY；
/// 输出画布为变换后外接框，框外透明。默认恒等。
/// </summary>
public readonly struct AffineOptions
{
    private readonly double? _m11;
    private readonly double? _m22;
    private readonly ResamplerKind? _resampler;

    /// <summary>默认选项（等价于 <c>default</c>）：恒等矩阵、无平移、Bilinear。</summary>
    public static AffineOptions Default => default;

    /// <summary>矩阵元素 M11，默认 1。</summary>
    public double M11
    {
        get => _m11 ?? 1.0;
        init => _m11 = value;
    }

    /// <summary>矩阵元素 M12（x 对 y 的贡献），默认 0。</summary>
    public double M12 { get; init; }

    /// <summary>矩阵元素 M21（y 对 x 的贡献），默认 0。</summary>
    public double M21 { get; init; }

    /// <summary>矩阵元素 M22，默认 1。</summary>
    public double M22
    {
        get => _m22 ?? 1.0;
        init => _m22 = value;
    }

    /// <summary>X 方向平移，默认 0。</summary>
    public double OffsetX { get; init; }

    /// <summary>Y 方向平移，默认 0。</summary>
    public double OffsetY { get; init; }

    /// <summary>采样器，支持 Nearest 与 Bilinear，默认 Bilinear；未定义的枚举值在 init 抛。</summary>
    public ResamplerKind Resampler
    {
        get => _resampler ?? ResamplerKind.Bilinear;
        init
        {
            OptionRange.Defined(value, nameof(Resampler));
            _resampler = value;
        }
    }
}

/// <summary>Pad 背景色，默认完全透明。</summary>
public readonly struct PadOptions
{
    /// <summary>默认选项（等价于 <c>default</c>）：完全透明背景。</summary>
    public static PadOptions Default => default;

    /// <summary>红色分量，默认 0。</summary>
    public byte Red { get; init; }

    /// <summary>绿色分量，默认 0。</summary>
    public byte Green { get; init; }

    /// <summary>蓝色分量，默认 0。</summary>
    public byte Blue { get; init; }

    /// <summary>alpha 分量，默认 0（透明）。</summary>
    public byte Alpha { get; init; }
}
