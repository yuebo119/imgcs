namespace ImgCs;

/// <summary>
/// 解码安全上限。所有值只能收紧项目硬限制；<see cref="Default"/> 等价于 <c>default</c>。
/// </summary>
public readonly struct DecodeOptions : IEquatable<DecodeOptions>
{
    private const int HardMaxEdge = 65535;
    private const long HardMaxPixels = 100_000_000;
    private readonly int _maxEdge;
    private readonly long _maxPixels;
    private readonly long _maxInputBytes;
    private readonly PixelFormat _pixelFormat;
    private readonly bool _applyOrientation;
    private readonly int _scaleDenom;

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
    /// 当前只对 JPEG 与 TIFF 生效（这两个格式的 Orientation 语义最常用）。
    /// </summary>
    public bool ApplyOrientation
    {
        get => _applyOrientation;
        init => _applyOrientation = value;
    }

    /// <summary>
    /// DCT 缩放分母（ADR-019）：取值 1（默认，原尺寸）或 8。只对 JPEG 的 4:4:4 与灰度生效，
    /// 其它格式或采样布局返回 <see cref="DecodeError.UnsupportedFeature"/> 而不静默退回原尺寸。
    /// 取 8 时输出尺寸为 <c>ceil(width/8) × ceil(height/8)</c>，解码只取每个 8×8 块的 DC 系数。
    /// </summary>
    public int ScaleDenom
    {
        get => _scaleDenom == 0 ? 1 : _scaleDenom;
        init
        {
            if (value is not (1 or 8)) throw new ArgumentOutOfRangeException(nameof(value), "ScaleDenom 只支持 1 或 8");
            _scaleDenom = value;
        }
    }

    /// <summary>单边最大像素数，范围 1 至 <see cref="HardMaxEdge"/>。</summary>
    public int MaxEdge
    {
        get => _maxEdge == 0 ? HardMaxEdge : _maxEdge;
        init
        {
            if (value <= 0 || value > HardMaxEdge) throw new ArgumentOutOfRangeException(nameof(value));
            _maxEdge = value;
        }
    }

    /// <summary>单图最大像素总数，范围 1 至 <see cref="HardMaxPixels"/>。</summary>
    public long MaxPixels
    {
        get => _maxPixels == 0 ? HardMaxPixels : _maxPixels;
        init
        {
            if (value <= 0 || value > HardMaxPixels) throw new ArgumentOutOfRangeException(nameof(value));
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

    /// <summary>尺寸是否同时满足本实例的边长与像素上限。</summary>
    public bool IsValid(int width, int height) =>
        width > 0 && height > 0 &&
        width <= MaxEdge && height <= MaxEdge &&
        (long)width * height <= MaxPixels;

    /// <summary>输入长度是否不超过本实例的字节上限。</summary>
    public bool IsInputLengthValid(int length) => length >= 0 && length <= MaxInputBytes;

    public bool Equals(DecodeOptions other) =>
        _maxEdge == other._maxEdge && _maxPixels == other._maxPixels && _maxInputBytes == other._maxInputBytes &&
        _pixelFormat == other._pixelFormat && _applyOrientation == other._applyOrientation &&
        ScaleDenom == other.ScaleDenom;

    public override bool Equals(object? obj) => obj is DecodeOptions other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(_maxEdge, _maxPixels, _maxInputBytes, (byte)_pixelFormat, _applyOrientation, ScaleDenom);
}
