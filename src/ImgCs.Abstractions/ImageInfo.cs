namespace ImgCs;

/// <summary>
/// 图像头信息。所有字段只描述源数据，不做色彩空间转换。
/// </summary>
public readonly struct ImageInfo : IEquatable<ImageInfo>
{
    /// <summary>构造头信息；默认 8 位、无 alpha、非隔行。</summary>
    public ImageInfo(ImageFormat format, int width, int height, byte bitsPerChannel = 8, bool hasAlpha = false, bool isInterlaced = false)
    {
        Format = format;
        Width = width;
        Height = height;
        BitsPerChannel = bitsPerChannel;
        HasAlpha = hasAlpha;
        IsInterlaced = isInterlaced;
    }

    /// <summary>识别出的格式。</summary>
    public ImageFormat Format { get; }

    /// <summary>像素宽度，正整数。</summary>
    public int Width { get; }

    /// <summary>像素高度，正整数。</summary>
    public int Height { get; }

    /// <summary>
    /// 源数据每通道位深（1、2、4、8、16）。BMP/TGA 的真彩统一报告 8；索引格式报告索引位深。
    /// 输出位深由 <see cref="DecodeOptions"/> 的 <c>PixelFormat</c> 决定：8 位与 16 位布局都可能，
    /// 不是「统一 8 位」（ADR-018）。需要输出布局字节数用 <see cref="PixelFormatExtensions.GetBytesPerPixel"/>。
    /// </summary>
    public byte BitsPerChannel { get; }

    /// <summary>源数据是否携带 alpha 通道或透明索引。</summary>
    public bool HasAlpha { get; }

    /// <summary>是否为隔行/交错扫描（PNG Adam7、JPEG 渐进式按扫描处理，见对应解码器）。</summary>
    public bool IsInterlaced { get; }

    /// <summary>按 RGBA8 计的像素字节数：<c>Width × Height × 4</c>。</summary>
    public long Rgba8ByteCount => (long)Width * Height * 4;

    /// <inheritdoc/>
    public bool Equals(ImageInfo other) =>
        Format == other.Format && Width == other.Width && Height == other.Height &&
        BitsPerChannel == other.BitsPerChannel && HasAlpha == other.HasAlpha && IsInterlaced == other.IsInterlaced;

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is ImageInfo other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine((byte)Format, Width, Height, BitsPerChannel, HasAlpha, IsInterlaced);

    /// <summary>逐字段相等。</summary>
    public static bool operator ==(ImageInfo left, ImageInfo right) => left.Equals(right);

    /// <summary>逐字段不等。</summary>
    public static bool operator !=(ImageInfo left, ImageInfo right) => !left.Equals(right);

    /// <inheritdoc/>
    public override string ToString() =>
        $"{Format} {Width}x{Height} depth={BitsPerChannel} alpha={HasAlpha} interlaced={IsInterlaced}";
}
