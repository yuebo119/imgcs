namespace ImgCs;

/// <summary>
/// 图像头信息。所有字段只描述源数据，不做色彩空间转换。
/// </summary>
public readonly struct ImageInfo : IEquatable<ImageInfo>
{
    /// <summary>构造头信息：8 位、无 alpha、非隔行、方向 1、无 ICC、非灰度、有损、单帧。</summary>
    public ImageInfo(ImageFormat format, int width, int height)
        : this(format, width, height, bitsPerChannel: 8, hasAlpha: false, isInterlaced: false, orientation: 1, hasIccProfile: false, isGrayscale: false, isLossless: false, frameCount: 1)
    {
    }

    /// <summary>构造头信息：方向 1、无 ICC、非灰度、有损、单帧。</summary>
    public ImageInfo(ImageFormat format, int width, int height, byte bitsPerChannel, bool hasAlpha, bool isInterlaced)
        : this(format, width, height, bitsPerChannel, hasAlpha, isInterlaced, orientation: 1, hasIccProfile: false, isGrayscale: false, isLossless: false, frameCount: 1)
    {
    }

    /// <summary>
    /// 构造完整头信息（ADR-035）。解析器用本构造器上报全部字段；
    /// <paramref name="orientation"/> 越界按 1 处理，<paramref name="frameCount"/> 小于 1 按 1 处理。
    /// </summary>
    public ImageInfo(
        ImageFormat format,
        int width,
        int height,
        byte bitsPerChannel,
        bool hasAlpha,
        bool isInterlaced,
        byte orientation,
        bool hasIccProfile,
        bool isGrayscale,
        bool isLossless,
        int frameCount)
    {
        Format = format;
        Width = width;
        Height = height;
        BitsPerChannel = bitsPerChannel;
        HasAlpha = hasAlpha;
        IsInterlaced = isInterlaced;
        Orientation = orientation is >= 1 and <= 8 ? orientation : (byte)1;
        HasIccProfile = hasIccProfile;
        IsGrayscale = isGrayscale;
        IsLossless = isLossless;
        FrameCount = frameCount < 1 ? 1 : frameCount;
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

    /// <summary>
    /// EXIF Orientation 值，范围 1..8；无 EXIF 或未定义时为 1（正常方向）。
    /// 与 <see cref="ImageMetadata.Orientation"/> 同语义；与 <c>TryReadMetadata</c> 的对应字段逐值一致。
    /// </summary>
    public byte Orientation { get; }

    /// <summary>是否携带 ICC 色彩配置文件块（只报存在性，不解压 PNG 的 iCCP）。</summary>
    public bool HasIccProfile { get; }

    /// <summary>
    /// 格式声明的单通道源：PNG color type 0/4、JPEG 分量数 1、TIFF Photometric 0/1、BMP 灰度调色板。
    /// 只看格式声明，不扫像素内容；以 RGB 存储的灰度内容返回 false。
    /// </summary>
    public bool IsGrayscale { get; }

    /// <summary>
    /// 格式与编码声明是否无损：PNG/GIF/BMP/QOI/TGA/PBM 与无 JPEG 压缩的 TIFF 为 true；
    /// JPEG 为 false；WebP 按 VP8L 与 VP8 判定；EXR 按压缩方式判定。
    /// 动画 WebP 混合帧按首帧判定，逐帧精确判断用 <c>TryEnumerateFrames</c>。
    /// </summary>
    public bool IsLossless { get; }

    /// <summary>动画帧数，静态图为 1。只统计动画帧；TIFF 多页用 <c>TryReadPageCount</c>，ICO 多尺寸用 <c>TryReadIconInfo</c>。</summary>
    public int FrameCount { get; }

    /// <summary>按 RGBA8 计的像素字节数：<c>Width × Height × 4</c>。</summary>
    public long Rgba8ByteCount => (long)Width * Height * 4;

    /// <inheritdoc/>
    public bool Equals(ImageInfo other) =>
        Format == other.Format && Width == other.Width && Height == other.Height &&
        BitsPerChannel == other.BitsPerChannel && HasAlpha == other.HasAlpha && IsInterlaced == other.IsInterlaced &&
        Orientation == other.Orientation && HasIccProfile == other.HasIccProfile && IsGrayscale == other.IsGrayscale &&
        IsLossless == other.IsLossless && FrameCount == other.FrameCount;

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is ImageInfo other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add((byte)Format);
        hash.Add(Width);
        hash.Add(Height);
        hash.Add(BitsPerChannel);
        hash.Add(HasAlpha);
        hash.Add(IsInterlaced);
        hash.Add(Orientation);
        hash.Add(HasIccProfile);
        hash.Add(IsGrayscale);
        hash.Add(IsLossless);
        hash.Add(FrameCount);
        return hash.ToHashCode();
    }

    /// <summary>逐字段相等。</summary>
    public static bool operator ==(ImageInfo left, ImageInfo right) => left.Equals(right);

    /// <summary>逐字段不等。</summary>
    public static bool operator !=(ImageInfo left, ImageInfo right) => !left.Equals(right);

    /// <inheritdoc/>
    public override string ToString() =>
        $"{Format} {Width}x{Height} depth={BitsPerChannel} alpha={HasAlpha} interlaced={IsInterlaced} " +
        $"orientation={Orientation} icc={HasIccProfile} gray={IsGrayscale} lossless={IsLossless} frames={FrameCount}";
}
