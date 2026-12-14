namespace ImgCs;

/// <summary>
/// 解码安全上限。所有值只能收紧项目硬限制；<see cref="Default"/> 等价于 <c>default</c>。
/// </summary>
public readonly struct DecodeOptions : IEquatable<DecodeOptions>
{
    private readonly int _maxEdge;
    private readonly long _maxPixels;
    private readonly long _maxInputBytes;
    private readonly PixelFormat _pixelFormat;
    private readonly bool _applyOrientation;
    private readonly int _scaleDenom;
    private readonly CancellationToken _cancellationToken;
    private readonly bool _allowAboveDefaultPixels;
    private readonly long _maxWorkingSetBytes;

    /// <summary>默认选项（等价于 <c>default</c>）：项目硬上限、Rgba32 输出、不转正、原尺寸、无取消、不放宽。</summary>
    public static DecodeOptions Default => default;

    /// <summary>输出像素布局，默认 <see cref="ImgCs.PixelFormat.Rgba32"/>（零拷贝直写）。未定义枚举值在 init 抛。</summary>
    public PixelFormat PixelFormat
    {
        get => _pixelFormat;
        init
        {
            // 审计修复（2026-12-14）：与其余枚举选项同口径，未定义值在构造点拒绝。
            OptionGuard.Defined(value, nameof(PixelFormat));
            _pixelFormat = value;
        }
    }

    /// <summary>
    /// 是否按 EXIF Orientation 自动转正（ADR-018）。默认 <c>false</c>：解码输出与源像素顺序一致。
    /// 置 <c>true</c> 时对 Orientation 2..8 做对应变换，输出尺寸在 5..8 时宽高互换。
    /// 对 JPEG（APP1）、PNG（eXIf）与 WebP（EXIF）生效（ADR-035）；TIFF 的 Orientation 2..8 在解析阶段即被拒绝（format-scope 2.1），其余格式恒为 1。
    /// </summary>
    public bool ApplyOrientation
    {
        get => _applyOrientation;
        init => _applyOrientation = value;
    }

    /// <summary>
    /// DCT 缩放分母（ADR-019 / ADR-020）：取值 1（默认，原尺寸）、2、4 或 8。只对 JPEG 生效，
    /// 其它格式忽略并返回原尺寸。取 N 时输出尺寸为 <c>ceil(width/N) × ceil(height/N)</c>：
    /// 2 与 4 走缩减 IDCT，8 只取每个 8×8 块的 DC 系数。
    /// </summary>
    public int ScaleDenom
    {
        get => _scaleDenom == 0 ? 1 : _scaleDenom;
        init
        {
            if (value is not (1 or 2 or 4 or 8)) throw new ArgumentOutOfRangeException(nameof(value), "ScaleDenom 只支持 1、2、4 或 8");
            _scaleDenom = value;
        }
    }

    /// <summary>单边最大像素数，范围 1 至 <see cref="ImageSizeLimits.MaxEdge"/>。</summary>
    public int MaxEdge
    {
        get => _maxEdge == 0 ? ImageSizeLimits.MaxEdge : _maxEdge;
        init
        {
            if (value <= 0 || value > ImageSizeLimits.MaxEdge) throw new ArgumentOutOfRangeException(nameof(value));
            _maxEdge = value;
        }
    }

    /// <summary>
    /// 单图最大像素总数。默认在 <see cref="AllowAboveDefaultPixels"/> 为 false 时取项目硬上限
    /// （一亿像素）；开关为 true 且本属性未显式设置时取 <see cref="ImageSizeLimits.AbsoluteMaxPixels"/>。
    /// 显式值范围 1 至 <see cref="ImageSizeLimits.AbsoluteMaxPixels"/>。
    /// </summary>
    public long MaxPixels
    {
        get => _maxPixels == 0
            ? (_allowAboveDefaultPixels ? ImageSizeLimits.AbsoluteMaxPixels : ImageSizeLimits.MaxPixels)
            : _maxPixels;
        init
        {
            if (value <= 0 || value > ImageSizeLimits.AbsoluteMaxPixels) throw new ArgumentOutOfRangeException(nameof(value));
            _maxPixels = value;
        }
    }

    /// <summary>输入字节上限，范围 1 至 <see cref="int.MaxValue"/>。</summary>
    public long MaxInputBytes
    {
        get => _maxInputBytes == 0 ? int.MaxValue : _maxInputBytes;
        init
        {
            if (value <= 0 || value > int.MaxValue) throw new ArgumentOutOfRangeException(nameof(value));
            _maxInputBytes = value;
        }
    }

    /// <summary>
    /// 是否允许超过默认一亿像素上限（ADR-035，对应 IR-15）。默认 false，行为与现状一致。
    /// 置 true 时上限取 <see cref="MaxPixels"/>（未显式设置则为五亿像素的绝对上限）；
    /// 解码器分配前按目标布局估算工作集，超过 <see cref="MaxWorkingSetBytes"/> 时拒绝。
    /// </summary>
    public bool AllowAboveDefaultPixels
    {
        get => _allowAboveDefaultPixels;
        init => _allowAboveDefaultPixels = value;
    }

    /// <summary>
    /// 解码预算（字节）。0 表示不限制（默认）。非零时按<b>输出像素缓冲</b>估算并拒绝超预算请求
    /// （宽 × 高 × 输出每像素字节数）；行缓冲、中转缓冲与格式内部状态（如 JPEG 系数）另计，
    /// 不在本预算内。此口径为 2026-12-14 审计后的明确约定，旧文档所称"含行缓冲与内部状态"与实现不符。
    /// </summary>
    public long MaxWorkingSetBytes
    {
        get => _maxWorkingSetBytes;
        init
        {
            if (value < 0) throw new ArgumentOutOfRangeException(nameof(value), "MaxWorkingSetBytes 不能为负");
            _maxWorkingSetBytes = value;
        }
    }

    /// <summary>
    /// 取消令牌（ADR-035，对应 IR-21）。默认 <see cref="CancellationToken.None"/>。
    /// 解码器在块级或行级边界检查；取消返回 <see cref="DecodeError.Cancelled"/>，不抛异常。
    /// </summary>
    public CancellationToken CancellationToken
    {
        get => _cancellationToken;
        init => _cancellationToken = value;
    }

    /// <summary>生效的单图像素上限：未放宽时不超过项目默认上限，放宽后取 <see cref="MaxPixels"/>。</summary>
    private long EffectiveMaxPixels =>
        _allowAboveDefaultPixels ? MaxPixels : Math.Min(MaxPixels, ImageSizeLimits.MaxPixels);

    /// <summary>尺寸是否同时满足全局硬上限（<see cref="ImageSizeLimits"/>）与本实例的收紧上限。</summary>
    public bool IsValid(int width, int height) =>
        width > 0 && height > 0 &&
        width <= MaxEdge && height <= MaxEdge &&
        (long)width * height <= EffectiveMaxPixels;

    /// <summary>输入长度是否不超过本实例的字节上限。</summary>
    public bool IsInputLengthValid(int length) => length >= 0 && length <= MaxInputBytes;

    /// <inheritdoc/>
    // TP10/T-G21：等价性按生效值比较——default 与显式设为生效值（如 MaxEdge=65535）的实例相等。
    public bool Equals(DecodeOptions other) =>
        MaxEdge == other.MaxEdge && EffectiveMaxPixels == other.EffectiveMaxPixels && MaxInputBytes == other.MaxInputBytes &&
        _pixelFormat == other._pixelFormat && _applyOrientation == other._applyOrientation &&
        ScaleDenom == other.ScaleDenom && _cancellationToken.Equals(other._cancellationToken) &&
        _allowAboveDefaultPixels == other._allowAboveDefaultPixels && _maxWorkingSetBytes == other._maxWorkingSetBytes;

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is DecodeOptions other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(MaxEdge);
        hash.Add(EffectiveMaxPixels);
        hash.Add(MaxInputBytes);
        hash.Add((byte)_pixelFormat);
        hash.Add(_applyOrientation);
        hash.Add(ScaleDenom);
        hash.Add(_cancellationToken);
        hash.Add(_allowAboveDefaultPixels);
        hash.Add(_maxWorkingSetBytes);
        return hash.ToHashCode();
    }
}
