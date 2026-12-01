using ImgCs.Codecs.Exr;
using ImgCs.Codecs.Jpeg;
using ImgCs.Codecs.Png;
using ImgCs.Core;
using ImgCs.Codecs.Qoi;
using ImgCs.Codecs.Pbm;
using ImgCs.Codecs.Bmp;
using ImgCs.Codecs.Tga;
using ImgCs.Codecs.Gif;
using ImgCs.Codecs.Tiff;
using ImgCs.Codecs.Webp;

namespace ImgCs;

/// <summary>
/// 门面：格式识别与编解码入口。全部静态方法，按格式 switch 分派，热路径无接口与虚调用。
/// </summary>
public static partial class ImageCodec
{
    /// <summary>从前缀字节判定格式（FR-A-01）。无法识别返回 <see cref="ImageFormat.Unknown"/>。</summary>
    public static ImageFormat DetectFormat(ReadOnlySpan<byte> data) => FormatDetector.Detect(data);

    /// <summary>按解码安全上限读取图像头信息而不完整解码（FR-D-03）。</summary>
    public static bool TryReadInfo(ReadOnlySpan<byte> data, out ImageInfo info, out DecodeError error, in DecodeOptions options = default)
    {
        if (!TryDecode(data, default, 0, DecodeMode.InfoOnly, options, out var result)) return Fail(result, out info, out error);
        info = result.Info;
        error = result.Error;
        return true;
    }

    /// <summary>按解码安全上限解码到调用方缓冲；目标不足返回 DestinationTooSmall（FR-D-02）。</summary>
    public static bool TryDecodeInto(ReadOnlySpan<byte> data, Span<byte> destination, int destinationStride, out ImageInfo info, out DecodeError error, in DecodeOptions options = default)
    {
        if (!TryDecode(data, destination, destinationStride, DecodeMode.DecodeInto, options, out var result)) return Fail(result, out info, out error);
        info = result.Info;
        error = result.Error;
        return true;
    }

    /// <summary>解码为新建的 RGBA8 缓冲。</summary>
    public static bool TryDecode(ReadOnlySpan<byte> data, out byte[] rgba, out ImageInfo info, out DecodeError error, in DecodeOptions options = default)
    {
        rgba = [];
        if (!TryDecode(data, default, 0, DecodeMode.DecodeAllocate, options, out var result)) return Fail(result, out info, out error);
        rgba = result.AllocatedRgba!;
        info = result.Info;
        error = result.Error;
        return true;
    }

    private static bool Fail(in DecodeResult result, out ImageInfo info, out DecodeError error)
    {
        info = default;
        error = result.Error;
        return false;
    }

    private static bool TryDecode(ReadOnlySpan<byte> data, Span<byte> destination, int stride, DecodeMode mode, in DecodeOptions options, out DecodeResult result)
    {
        var format = FormatDetector.Detect(data);
        var request = new DecodeRequest(data, new PixelDestination(destination, stride), options, mode);
        switch (format)
        {
            case ImageFormat.Jpeg:
                return JpegCodec.TryDecode(in request, out result);
            case ImageFormat.Png:
                return PngCodec.TryDecode(in request, out result);
            case ImageFormat.Qoi:
                return QoiCodec.TryDecode(in request, out result);
            case ImageFormat.Pbm:
                return PbmCodec.TryDecode(in request, out result);
            case ImageFormat.Bmp:
                return BmpCodec.TryDecode(in request, out result);
            case ImageFormat.Tga:
                return TgaCodec.TryDecode(in request, out result);
            case ImageFormat.Gif:
                return GifCodec.TryDecode(in request, out result);
            case ImageFormat.Tiff:
                return TiffCodec.TryDecode(in request, out result);
            case ImageFormat.Webp:
                return WebpCodec.TryDecode(in request, out result);
            case ImageFormat.Ico:
            case ImageFormat.Cur:
            case ImageFormat.Ani:
                return TryDecodeIcon(in request, format, out result);
            case ImageFormat.Exr:
                if (request.Mode == DecodeMode.InfoOnly)
                {
                    if (ExrCodec.TryReadInfo(request.Input, request.Options, out var exrInfo, out var exrError))
                    {
                        result = new DecodeResult(exrInfo, DecodeError.None, null);
                        return true;
                    }

                    result = DecodeResult.Failure(exrError);
                    return false;
                }

                result = DecodeResult.Failure(DecodeError.UnsupportedFeature);
                return false;
            default:
                result = DecodeResult.Failure(format == ImageFormat.Unknown ? DecodeError.InvalidSignature : DecodeError.UnsupportedFeature);
                return false;
        }
    }

    /// <summary>编码所需的最大字节上界；格式未实现编码方向时返回 0。</summary>
    public static int GetMaxEncodedSize(int width, int height, ImageFormat format)
    {
        if (!DecodeOptions.Default.IsValid(width, height)) return 0;

        return format switch
        {
            ImageFormat.Jpeg => JpegCodec.GetMaxEncodedSize(width, height),
            ImageFormat.Png => PngCodec.GetMaxEncodedSize(width, height),
            ImageFormat.Qoi => QoiCodec.GetMaxEncodedSize(width, height),
            ImageFormat.Pbm => PbmCodec.GetMaxEncodedSize(width, height),
            ImageFormat.Bmp => BmpCodec.GetMaxEncodedSize(width, height),
            ImageFormat.Tga => TgaCodec.GetMaxEncodedSize(width, height),
            ImageFormat.Gif => GifCodec.GetMaxEncodedSize(width, height),
            ImageFormat.Tiff => TiffCodec.GetMaxEncodedSize(width, height),
            ImageFormat.Webp => WebpCodec.GetMaxEncodedSize(width, height),
            ImageFormat.Ico or ImageFormat.Cur => GetMaxIconEncodedSize(width, height),
            ImageFormat.Ani => 0,
            ImageFormat.Exr => ExrCodec.GetMaxEncodedSize(width, height),
            _ => 0,
        };
    }
}
