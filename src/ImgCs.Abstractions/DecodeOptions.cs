namespace ImgCs;

/// <summary>
/// 解码安全上限。所有值只能收紧项目硬限制；<see cref="Default"/> 等价于 <c>default</c>。
/// </summary>
public readonly struct DecodeOptions : IEquatable<DecodeOptions>
{
    private readonly int _maxEdge;
    private readonly long _maxPixels;
    private readonly long _maxInputBytes;

    public static DecodeOptions Default => default;

    /// <summary>单边最大像素数，范围 1 至 <see cref="ImageLimits.MaxEdge"/>。</summary>
    public int MaxEdge
    {
        get => _maxEdge == 0 ? ImageLimits.MaxEdge : _maxEdge;
        init
        {
            if (value <= 0 || value > ImageLimits.MaxEdge) throw new ArgumentOutOfRangeException(nameof(value));
            _maxEdge = value;
        }
    }

    /// <summary>单图最大像素总数，范围 1 至 <see cref="ImageLimits.MaxPixels"/>。</summary>
    public long MaxPixels
    {
        get => _maxPixels == 0 ? ImageLimits.MaxPixels : _maxPixels;
        init
        {
            if (value <= 0 || value > ImageLimits.MaxPixels) throw new ArgumentOutOfRangeException(nameof(value));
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
        _maxEdge == other._maxEdge && _maxPixels == other._maxPixels && _maxInputBytes == other._maxInputBytes;

    public override bool Equals(object? obj) => obj is DecodeOptions other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(_maxEdge, _maxPixels, _maxInputBytes);
}
