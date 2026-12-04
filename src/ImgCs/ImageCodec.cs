using ImgCs.Codecs.Exr;
using ImgCs.Codecs.Jpeg;
using ImgCs.Codecs.Png;
using ImgCs.Codecs.Qoi;
using ImgCs.Core;
using ImgCs.Core.Capabilities;
using ImgCs.Primitives.Memory;
using ImgCs.Primitives.Pixels;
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
        if (!TryDecodeCore(data, default, 0, DecodeMode.InfoOnly, options, out var result)) return Fail(result, out info, out error);
        info = result.Info;
        error = result.Error;
        return true;
    }

    /// <summary>16 位布局请求：源位深超过 8 时判定为应拒绝（ADR-022 决策 3）。头部不可读时返回 false，交由后续路径报具体错误。</summary>
    private static bool RejectsHighDepthSource(ReadOnlySpan<byte> data, in DecodeOptions options) =>
        TryReadInfo(data, out var headerInfo, out _, options) && headerInfo.BitsPerChannel > 8;

    /// <summary>按解码安全上限解码到调用方缓冲；目标不足返回 DestinationTooSmall（FR-D-02）。</summary>
    public static bool TryDecodeInto(ReadOnlySpan<byte> data, Span<byte> destination, int destinationStride, out ImageInfo info, out DecodeError error, in DecodeOptions options = default)
    {
        if (GetBytesPerPixel(options.PixelFormat) == 0)
        {
            info = default;
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        if (options.PixelFormat == PixelFormat.Rgba32 && !options.ApplyOrientation)
        {
            if (!TryDecodeCore(data, destination, destinationStride, DecodeMode.DecodeInto, options, out var result)) return Fail(result, out info, out error);
            info = result.Info;
            error = result.Error;
            return true;
        }

        // 16 位源请求 16 位布局：先读头判定并拒绝，避免为注定失败的请求分配整图（ADR-022 决策 3）。
        if (PixelFormatInfo.Is16Bit(options.PixelFormat) && RejectsHighDepthSource(data, options))
        {
            info = default;
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        // 需要中转的情形（非 Rgba32 布局，或需按 EXIF Orientation 重排，见 ADR-016 / ADR-018）。
        if (options.ApplyOrientation)
        {
            // Orientation 需「解码整图 + 重排整图」两块同时存活；池默认只保留单块时第二块会
            // 直接 GC 分配。沿用 DecodeAllocate（整图 GC）+ ApplyOrientationInto 的池 scratch（O-20）。
            if (!TryDecodeCore(data, default, 0, DecodeMode.DecodeAllocate, options, out var allocResult)) return Fail(allocResult, out info, out error);
            var allocated = allocResult.AllocatedRgba!;
            var sourceInfo = allocResult.Info;
            if (PixelFormatInfo.Is16Bit(options.PixelFormat) && sourceInfo.BitsPerChannel > 8)
            {
                info = default;
                error = DecodeError.UnsupportedFeature;
                return false;
            }

            info = sourceInfo;
            return FacadePost.ApplyOrientationInto(allocated, ref info, data, destination, destinationStride, options.PixelFormat, out error);
        }

        // T-O04：非 Rgba32 且无需方向重排时，RGBA8 中转缓冲改为池租借 + DecodeInto
        // （此前 DecodeAllocate 每次整图 GC 分配，1080p 约 8.3 MB/次）。输出直写调用方缓冲，
        // 中间物在 finally 归还。
        if (!TryReadInfo(data, out var headerInfo, out error, options))
        {
            info = default;
            return false;
        }

        var temporaryBytes = (long)headerInfo.Width * headerInfo.Height * 4;
        if (temporaryBytes > int.MaxValue)
        {
            info = default;
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        var temporary = BufferPool.Rent((int)temporaryBytes);
        try
        {
            if (!TryDecodeCore(data, temporary, headerInfo.Width * 4, DecodeMode.DecodeInto, options, out var decoded))
            {
                return Fail(decoded, out info, out error);
            }

            var decodedInfo = decoded.Info;

            // 后置复检：预检与解码所见位深不一致时仍显式拒绝，不静默降质。
            if (PixelFormatInfo.Is16Bit(options.PixelFormat) && decodedInfo.BitsPerChannel > 8)
            {
                info = default;
                error = DecodeError.UnsupportedFeature;
                return false;
            }

            info = decodedInfo;
            return FacadePost.ConvertLayout(temporary, decodedInfo, destination, destinationStride, options.PixelFormat, out error);
        }
        finally
        {
            BufferPool.Return(temporary);
        }
    }

    /// <summary>解码为新建缓冲；默认 RGBA8，<see cref="DecodeOptions.PixelFormat"/> 指定其它布局时按该布局分配。</summary>
    public static bool TryDecode(ReadOnlySpan<byte> data, out byte[] rgba, out ImageInfo info, out DecodeError error, in DecodeOptions options = default)
    {
        rgba = [];
        if (GetBytesPerPixel(options.PixelFormat) == 0)
        {
            info = default;
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        // 16 位源请求 16 位布局：先读头判定并拒绝，避免整图分配（理由同 TryDecodeInto）。
        if (PixelFormatInfo.Is16Bit(options.PixelFormat) && RejectsHighDepthSource(data, options))
        {
            info = default;
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        if (!TryDecodeCore(data, default, 0, DecodeMode.DecodeAllocate, options, out var result)) return Fail(result, out info, out error);
        info = result.Info;
        error = result.Error;
        var source = result.AllocatedRgba!;

        // 后置复检：预检与解码所见位深不一致时仍显式拒绝。
        if (PixelFormatInfo.Is16Bit(options.PixelFormat) && info.BitsPerChannel > 8)
        {
            rgba = [];
            info = default;
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        if (options.ApplyOrientation)
        {
            FacadePost.ApplyOrientation(ref source, ref info, data);
        }

        if (options.PixelFormat == PixelFormat.Rgba32)
        {
            rgba = source;
            return true;
        }

        rgba = FacadePost.ConvertAllocate(source, info, options.PixelFormat);
        return true;
    }

    private static bool Fail(in DecodeResult result, out ImageInfo info, out DecodeError error)
    {
        info = default;
        error = result.Error;
        return false;
    }

    private static bool TryDecodeCore(ReadOnlySpan<byte> data, Span<byte> destination, int stride, DecodeMode mode, in DecodeOptions options, out DecodeResult result) =>
        TryDecodeCore(data, destination, stride, mode, options, out result, 0, int.MaxValue);

    private static bool TryDecodeCore(ReadOnlySpan<byte> data, Span<byte> destination, int stride, DecodeMode mode, in DecodeOptions options, out DecodeResult result, int rowStart, int rowEnd)
    {
        var format = FormatDetector.Detect(data);
        if (format == ImageFormat.Unknown)
        {
            result = DecodeResult.Failure(DecodeError.InvalidSignature);
            return false;
        }

        // 能力表前置（ADR-022 决策 1）：不支持的能力在解析前拒绝，零解析成本。
        var required = mode == DecodeMode.InfoOnly ? DecodeCapability.Info : DecodeCapability.Rgba8;
        if (!CodecCapabilityTable.SupportsDecode(format, required))
        {
            result = DecodeResult.Failure(DecodeError.UnsupportedFeature);
            return false;
        }

        var request = new DecodeRequest(data, new PixelDestination(destination, stride), options, mode, rowStart, rowEnd);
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
                // 能力表已拦截非 InfoOnly 的 byte 域请求（EXR 未声明 Rgba8）。
                return ExrCodec.TryDecode(in request, out result);
            default:
                result = DecodeResult.Failure(DecodeError.UnsupportedFeature);
                return false;
        }
    }

    /// <summary>
    /// float 输出域的解码核心（ADR-022 决策 2）。与 byte 域共用 codec 入口，
    /// 门面按域路由；能力表保证只有声明 Float32 的格式进入。
    /// </summary>
    private static bool TryDecodeCoreFloat(
        ReadOnlySpan<byte> data,
        Span<float> destination,
        int destinationStride,
        DecodeMode mode,
        in DecodeOptions options,
        out DecodeResult result)
    {
        var format = FormatDetector.Detect(data);
        if (format == ImageFormat.Unknown)
        {
            result = DecodeResult.Failure(DecodeError.InvalidSignature);
            return false;
        }

        if (!CodecCapabilityTable.SupportsDecode(format, DecodeCapability.Float32))
        {
            result = DecodeResult.Failure(DecodeError.UnsupportedFeature);
            return false;
        }

        var request = new DecodeRequest(data, destination, destinationStride, options, mode);
        return format switch
        {
            ImageFormat.Tiff => TiffCodec.TryDecode(in request, out result),
            ImageFormat.Exr => ExrCodec.TryDecode(in request, out result),
            _ => FailUnsupportedDecode(out result),
        };
    }

    private static bool FailUnsupportedDecode(out DecodeResult result)
    {
        result = DecodeResult.Failure(DecodeError.UnsupportedFeature);
        return false;
    }

    /// <summary>
    /// 像素布局的每像素字节数，用于按目标布局计算 stride 与容量（FR-D-09）。
    /// 未定义的枚举值返回 0，调用方据此判失败；位深为返回值乘 8。
    /// 实现在原语层（ADR-017），与图像处理层共用同一份推导。
    /// </summary>
    public static int GetBytesPerPixel(PixelFormat format) => PixelFormatInfo.BytesPerPixel(format);

    /// <summary>编码所需的最大字节上界；格式未实现编码方向时返回 0。</summary>
    public static int GetMaxEncodedSize(int width, int height, ImageFormat format)
    {
        if (!ImageSizeLimits.IsValid(width, height)) return 0;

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
