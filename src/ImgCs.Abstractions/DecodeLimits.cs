namespace ImgCs;

/// <summary>
/// 解码安全上限。所有值只能收紧 <see cref="ImageLimits"/>，不能放宽项目硬上限。
/// </summary>
public sealed class DecodeLimits
{
    public static DecodeLimits Default { get; } = new();

    private int _maxEdge = ImageLimits.MaxEdge;
    private long _maxPixels = ImageLimits.MaxPixels;
    private long _maxInputBytes = int.MaxValue;

    /// <summary>单边最大像素数，范围 1 至 <see cref="ImageLimits.MaxEdge"/>。</summary>
    public int MaxEdge
    {
        get => _maxEdge;
        init
        {
            if (value <= 0 || value > ImageLimits.MaxEdge) throw new ArgumentOutOfRangeException(nameof(value));
            _maxEdge = value;
        }
    }

    /// <summary>单图最大像素总数，范围 1 至 <see cref="ImageLimits.MaxPixels"/>。</summary>
    public long MaxPixels
    {
        get => _maxPixels;
        init
        {
            if (value <= 0 || value > ImageLimits.MaxPixels) throw new ArgumentOutOfRangeException(nameof(value));
            _maxPixels = value;
        }
    }

    /// <summary>输入字节上限，范围 1 至 <see cref="int.MaxValue"/>。</summary>
    public long MaxInputBytes
    {
        get => _maxInputBytes;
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
}
