using ImgCs.Codecs.Jpeg;
using ImgCs.Codecs.Png;
using ImgCs.Core;
using ImgCs.Core.Memory;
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
public static class ImageCodec
{
    /// <summary>从前缀字节判定格式（FR-A-01）。无法识别返回 <see cref="ImageFormat.Unknown"/>。</summary>
    public static ImageFormat DetectFormat(ReadOnlySpan<byte> data) => FormatDetector.Detect(data);

    /// <summary>按解码安全上限读取图像头信息而不完整解码（FR-D-03）。</summary>
    public static bool TryReadInfo(ReadOnlySpan<byte> data, out ImageInfo info, out DecodeError error, in DecodeOptions options = default)
    {
        if (options.Equals(DecodeOptions.Default)) return TryReadInfoCore(data, out info, out error);

        if (!options.IsInputLengthValid(data.Length))
        {
            info = default;
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        if (!TryReadInfoCore(data, out info, out error)) return false;
        if (!options.IsValid(info.Width, info.Height))
        {
            info = default;
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        return true;
    }

    private static bool TryReadInfoCore(ReadOnlySpan<byte> data, out ImageInfo info, out DecodeError error)
    {
        var format = FormatDetector.Detect(data);
        switch (format)
        {
            case ImageFormat.Jpeg:
                return JpegCodec.TryReadInfo(data, out info, out error);

            case ImageFormat.Png:
                return PngCodec.TryReadInfo(data, out info, out error);

            case ImageFormat.Qoi:
                return QoiCodec.TryReadInfo(data, out info, out error);

            case ImageFormat.Pbm:
                return PbmCodec.TryReadInfo(data, out info, out error);

            case ImageFormat.Bmp:
                return BmpCodec.TryReadInfo(data, out info, out error);

            case ImageFormat.Tga:
                return TgaCodec.TryReadInfo(data, out info, out error);

            case ImageFormat.Gif:
                return GifCodec.TryReadInfo(data, out info, out error);

            case ImageFormat.Tiff:
                return TiffCodec.TryReadInfo(data, out info, out error);

            case ImageFormat.Webp:
                return WebpCodec.TryReadInfo(data, out info, out error);

            default:
                info = default;
                error = format == ImageFormat.Unknown ? DecodeError.InvalidSignature : DecodeError.UnsupportedFeature;
                return false;
        }
    }

    /// <summary>按解码安全上限解码到调用方缓冲；目标不足返回 DestinationTooSmall（FR-D-02）。</summary>
    public static bool TryDecodeInto(ReadOnlySpan<byte> data, Span<byte> destination, int destinationStride, out ImageInfo info, out DecodeError error, in DecodeOptions options = default)
    {
        if (options.Equals(DecodeOptions.Default)) return TryDecodeIntoCore(data, destination, destinationStride, out info, out error);

        if (!TryReadInfo(data, out info, out error, options)) return false;
        if (!DestinationGuard.Ensure(destination, destinationStride, info.Width, info.Height, out error)) return false;
        return TryDecodeIntoCore(data, destination, destinationStride, out info, out error);
    }

    private static bool TryDecodeIntoCore(ReadOnlySpan<byte> data, Span<byte> destination, int destinationStride, out ImageInfo info, out DecodeError error)
    {
        var format = FormatDetector.Detect(data);
        switch (format)
        {
            case ImageFormat.Jpeg:
                return JpegCodec.TryDecodeInto(data, destination, destinationStride, out info, out error);

            case ImageFormat.Png:
                return PngCodec.TryDecodeInto(data, destination, destinationStride, out info, out error);

            case ImageFormat.Qoi:
                return QoiCodec.TryDecodeInto(data, destination, destinationStride, out info, out error);

            case ImageFormat.Pbm:
                return PbmCodec.TryDecodeInto(data, destination, destinationStride, out info, out error);

            case ImageFormat.Bmp:
                return BmpCodec.TryDecodeInto(data, destination, destinationStride, out info, out error);

            case ImageFormat.Tga:
                return TgaCodec.TryDecodeInto(data, destination, destinationStride, out info, out error);

            case ImageFormat.Gif:
                return GifCodec.TryDecodeInto(data, destination, destinationStride, out info, out error);

            case ImageFormat.Tiff:
                return TiffCodec.TryDecodeInto(data, destination, destinationStride, out info, out error);

            case ImageFormat.Webp:
                return WebpCodec.TryDecodeInto(data, destination, destinationStride, out info, out error);

            default:
                info = default;
                error = format == ImageFormat.Unknown ? DecodeError.InvalidSignature : DecodeError.UnsupportedFeature;
                return false;
        }
    }

    /// <summary>解码为新建的 RGBA8 缓冲。</summary>
    public static bool TryDecode(ReadOnlySpan<byte> data, out byte[] rgba, out ImageInfo info, out DecodeError error, in DecodeOptions options = default)
    {
        rgba = [];
        if (!TryReadInfo(data, out info, out error, options)) return false;

        var required = info.RgbaByteCount;
        if (required > int.MaxValue)
        {
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        var buffer = new byte[required];
        if (!TryDecodeInto(data, buffer, info.Width * 4, out info, out error, options)) return false;
        rgba = buffer;
        return true;
    }

    /// <summary>编码所需的最大字节上界；格式未实现编码方向时返回 0。</summary>
    public static int GetMaxEncodedSize(int width, int height, ImageFormat format, EncodeOptions? options)
    {
        _ = options;
        if (!ImageLimits.IsValid(width, height)) return 0;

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
            _ => 0,
        };
    }

    /// <summary>编码到调用方缓冲；目标不足时返回 false + BufferTooSmall，并写所需字节数（FR-E-04）。</summary>
    public static bool TryEncode(ReadOnlySpan<byte> rgba, int width, int height, int sourceStride, ImageFormat format, EncodeOptions? options, Span<byte> destination, out int bytesWritten, out EncodeError error)
    {
        bytesWritten = 0;
        error = EncodeError.None;

        if (!SourceGuard.Ensure(rgba, sourceStride, width, height, out error)) return false;

        if (!ImageLimits.IsValid(width, height))
        {
            error = EncodeError.DimensionTooLarge;
            return false;
        }

        switch (format)
        {
            case ImageFormat.Jpeg:
                if (options is not (null or JpegEncodeOptions))
                {
                    error = EncodeError.InvalidArgument;
                    return false;
                }

                return JpegCodec.TryEncode(rgba, width, height, sourceStride, (JpegEncodeOptions?)options ?? new JpegEncodeOptions(), destination, out bytesWritten, out error);

            case ImageFormat.Png:
                if (options is not (null or PngEncodeOptions))
                {
                    error = EncodeError.InvalidArgument;
                    return false;
                }

                return PngCodec.TryEncode(rgba, width, height, sourceStride, (PngEncodeOptions?)options ?? new PngEncodeOptions(), destination, out bytesWritten, out error);

            case ImageFormat.Qoi:
                if (options is not (null or QoiEncodeOptions))
                {
                    error = EncodeError.InvalidArgument;
                    return false;
                }

                return QoiCodec.TryEncode(rgba, width, height, sourceStride, destination, out bytesWritten, out error);

            case ImageFormat.Pbm:
                if (options is not (null or PbmEncodeOptions))
                {
                    error = EncodeError.InvalidArgument;
                    return false;
                }

                return PbmCodec.TryEncode(rgba, width, height, sourceStride, (PbmEncodeOptions?)options ?? new PbmEncodeOptions(), destination, out bytesWritten, out error);

            case ImageFormat.Bmp:
                if (options is not (null or BmpEncodeOptions))
                {
                    error = EncodeError.InvalidArgument;
                    return false;
                }

                return BmpCodec.TryEncode(rgba, width, height, sourceStride, (BmpEncodeOptions?)options ?? new BmpEncodeOptions(), destination, out bytesWritten, out error);

            case ImageFormat.Tga:
                if (options is not (null or TgaEncodeOptions))
                {
                    error = EncodeError.InvalidArgument;
                    return false;
                }

                return TgaCodec.TryEncode(rgba, width, height, sourceStride, (TgaEncodeOptions?)options ?? new TgaEncodeOptions(), destination, out bytesWritten, out error);

            case ImageFormat.Gif:
                if (options is not (null or GifEncodeOptions))
                {
                    error = EncodeError.InvalidArgument;
                    return false;
                }

                return GifCodec.TryEncode(rgba, width, height, sourceStride, (GifEncodeOptions?)options ?? new GifEncodeOptions(), destination, out bytesWritten, out error);

            case ImageFormat.Tiff:
                if (options is not (null or TiffEncodeOptions))
                {
                    error = EncodeError.InvalidArgument;
                    return false;
                }

                return TiffCodec.TryEncode(rgba, width, height, sourceStride, (TiffEncodeOptions?)options ?? new TiffEncodeOptions(), destination, out bytesWritten, out error);

            case ImageFormat.Webp:
                if (options is not (null or WebpEncodeOptions))
                {
                    error = EncodeError.InvalidArgument;
                    return false;
                }

                return WebpCodec.TryEncode(rgba, width, height, sourceStride, (WebpEncodeOptions?)options ?? new WebpEncodeOptions(), destination, out bytesWritten, out error);

            default:
                error = EncodeError.UnsupportedFormat;
                return false;
        }
    }
}
