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

    /// <summary>默认选项（等价于 <c>default</c>）：项目硬上限、Rgba32 输出、不转正、原尺寸。</summary>
    public static DecodeOptions Default => default;

    /// <summary>输出像素布局，默认 <see cref="ImgCs.PixelFormat.Rgba32"/>（零拷贝直写）。</summary>
    public PixelFormat PixelFormat
    {
        get => _pixelFormat;
        init => _pixelFormat = value;
    }

    /// <summary>
    /// 是否按 EXIF Orientation 自动转正（ADR-018）。默认 <c>false</c>：解码输出与源像素顺序一致。
    /// 置 <c>true</c> 时对 Orientation 2..8 做对应变换，输出尺寸在 5..8 时宽高互换。
    /// 只对 JPEG 生效；TIFF 的 Orientation 2..8 在解析阶段即被拒绝（format-scope 2.1），其余格式恒为 1。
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

    /// <summary>单图最大像素总数，范围 1 至 <see cref="ImageSizeLimits.MaxPixels"/>。</summary>
    public long MaxPixels
    {
        get => _maxPixels == 0 ? ImageSizeLimits.MaxPixels : _maxPixels;
        init
        {
            if (value <= 0 || value > ImageSizeLimits.MaxPixels) throw new ArgumentOutOfRangeException(nameof(value));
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

    /// <summary>尺寸是否同时满足全局硬上限（<see cref="ImageSizeLimits"/>）与本实例的收紧上限。</summary>
    public bool IsValid(int width, int height) =>
        ImageSizeLimits.IsValid(width, height) &&
        width <= MaxEdge && height <= MaxEdge &&
        (long)width * height <= MaxPixels;

    /// <summary>输入长度是否不超过本实例的字节上限。</summary>
    public bool IsInputLengthValid(int length) => length >= 0 && length <= MaxInputBytes;

    /// <inheritdoc/>
    public bool Equals(DecodeOptions other) =>
        _maxEdge == other._maxEdge && _maxPixels == other._maxPixels && _maxInputBytes == other._maxInputBytes &&
        _pixelFormat == other._pixelFormat && _applyOrientation == other._applyOrientation &&
        ScaleDenom == other.ScaleDenom;

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is DecodeOptions other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(_maxEdge, _maxPixels, _maxInputBytes, (byte)_pixelFormat, _applyOrientation, ScaleDenom);
}
