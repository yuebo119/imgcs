using ImgCs.Codecs.Jpeg;
using ImgCs.Codecs.Png;
using ImgCs.Codecs.Tiff;
using ImgCs.Codecs.Webp;

namespace ImgCs;

/// <summary>
/// 头信息里的元数据存在性探测（ADR-035，IR-03）：只扫块头或 IFD entry，不读取载荷、不解压。
/// 是 <c>ImageInfo.HasIccProfile</c> 的唯一判定点；格式不支持元数据时返回 false。
/// </summary>
internal static class MetadataPresence
{
    public static bool HasIccProfile(ImageFormat format, ReadOnlySpan<byte> data) => format switch
    {
        ImageFormat.Jpeg => JpegMetadata.HasIccProfile(data),
        ImageFormat.Png => PngMetadata.HasIccProfile(data),
        ImageFormat.Webp => WebpMetadata.HasIccProfile(data),
        ImageFormat.Tiff => TiffMetadata.HasIccProfile(data),
        _ => false,
    };
}
