namespace ImgCs;

/// <summary>
/// 门面：格式识别、能力查询与编解码入口。
/// 形态见 ADR-007：全部静态方法，按格式 switch 分派，热路径无接口与虚调用。
/// </summary>
public static class ImageCodec
{
    /// <summary>首版支持的格式数（与 docs/format-scope.md 第 2 节一致）。</summary>
    public const int SupportedFormatCount = 9;

    /// <summary>从前缀字节判定格式（FR-A-01）。无法识别返回 <see cref="ImageFormat.Unknown"/>。</summary>
    public static ImageFormat DetectFormat(ReadOnlySpan<byte> data) => FormatDetector.Detect(data);

    /// <summary>该格式是否提供解码方向。</summary>
    public static bool IsDecodeSupported(ImageFormat format) => CapabilityMatrix.IsDecodeSupported(format);

    /// <summary>该格式是否提供编码方向。</summary>
    public static bool IsEncodeSupported(ImageFormat format) => CapabilityMatrix.IsEncodeSupported(format);
}

/// <summary>
/// 能力声明表：9 格式 × 2 方向。与 docs/format-scope.md 第 2 节逐格核对，
/// 核对记录在 ADR-007「能力声明表」一节。
/// </summary>
internal static class CapabilityMatrix
{
    public static bool IsDecodeSupported(ImageFormat format) => format switch
    {
        ImageFormat.Jpeg => true,
        ImageFormat.Png => true,
        ImageFormat.Gif => true,
        ImageFormat.Bmp => true,
        ImageFormat.Tiff => true,
        ImageFormat.Webp => true,
        ImageFormat.Qoi => true,
        ImageFormat.Tga => true,
        ImageFormat.Pbm => true,
        _ => false,
    };

    public static bool IsEncodeSupported(ImageFormat format) => format switch
    {
        ImageFormat.Jpeg => true,
        ImageFormat.Png => true,
        ImageFormat.Gif => true,
        ImageFormat.Bmp => true,
        ImageFormat.Tiff => true,
        // WebP 有损编码首版不做（D-07），无损编码在范围内，因此方向整体计为支持。
        ImageFormat.Webp => true,
        ImageFormat.Qoi => true,
        ImageFormat.Tga => true,
        ImageFormat.Pbm => true,
        _ => false,
    };
}
