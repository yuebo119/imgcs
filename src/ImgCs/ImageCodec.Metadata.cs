// 元数据读取入口（ADR-018）：ICC / EXIF / XMP 原始块与 EXIF Orientation。
// 与解码分离：不触碰像素路径，不改变 ImageInfo 契约。
using ImgCs.Codecs.Jpeg;
using ImgCs.Codecs.Png;
using ImgCs.Codecs.Tiff;
using ImgCs.Codecs.Webp;

namespace ImgCs;

public static partial class ImageCodec
{
    /// <summary>
    /// 读取元数据块而不解码像素（ADR-018）。支持 PNG、JPEG、TIFF、WebP；
    /// 其它格式返回空快照且 <paramref name="error"/> 为 <see cref="DecodeError.None"/>（不是失败）。
    /// </summary>
    /// <remarks>
    /// 返回的 <see cref="ImageMetadata"/> 成员引用 <paramref name="data"/> 的底层缓冲
    /// （PNG 的 <c>iCCP</c> 例外：zlib 解压结果必然是新数组）。需要长期持有时调用方自行复制。
    /// 元数据块损坏不会让本方法失败——只是对应字段为空。
    /// </remarks>
    public static bool TryReadMetadata(
        ReadOnlyMemory<byte> data,
        out ImageMetadata metadata,
        out DecodeError error,
        in DecodeOptions options = default)
    {
        metadata = ImageMetadata.Empty;
        error = DecodeError.None;

        if (!options.IsInputLengthValid(data.Length))
        {
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        var format = FormatDetector.Detect(data.Span);
        switch (format)
        {
            case ImageFormat.Png:
                return PngMetadata.TryRead(data, out metadata, out error);
            case ImageFormat.Jpeg:
                return JpegMetadata.TryRead(data, out metadata, out error);
            case ImageFormat.Tiff:
                return TiffMetadata.TryRead(data, out metadata, out error);
            case ImageFormat.Webp:
                return WebpMetadata.TryRead(data, out metadata, out error);
            default:
                // 其余格式不携带本 ADR 覆盖的元数据块；空快照不是错误。
                return true;
        }
    }

    /// <summary>
    /// 读取 ICC profile 的 header 摘要（ADR-035，IR-10）：色彩空间、描述与有效性。
    /// 只读 128 字节 header 与描述标签，不做色彩转换、CMM 与完整校验；
    /// 损坏输入返回 <see cref="IccProfileInfo.Invalid"/>，不抛异常。
    /// </summary>
    public static IccProfileInfo ReadIccProfileInfo(ReadOnlySpan<byte> profile) => IccProfileReader.Read(profile);
}
