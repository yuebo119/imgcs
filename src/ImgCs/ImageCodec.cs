using ImgCs.Codecs.Exr;
using ImgCs.Codecs.Jpeg;
using ImgCs.Codecs.Png;
using ImgCs.Codecs.Qoi;
using ImgCs.Core;
using ImgCs.Core.Capabilities;
using ImgCs.Core.Pixels;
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

        // 需要中转的情形（非 Rgba32 布局，或需按 EXIF Orientation 重排，见 ADR-016 / ADR-018）：
        // 先解到 RGBA8 独立缓冲，再做布局转换与/或方向变换。
        if (!TryDecodeCore(data, default, 0, DecodeMode.DecodeAllocate, options, out var allocResult)) return Fail(allocResult, out info, out error);
        var allocated = allocResult.AllocatedRgba!;
        var sourceInfo = allocResult.Info;

        // 16 位源请求 16 位布局：当前链路经 RGBA8 中转会丢低 8 位。显式拒绝而不是静默降质
        // （ADR-022 决策 3）。8 位源升位路径不受影响。
        if (PixelFormatInfo.Is16Bit(options.PixelFormat) && sourceInfo.BitsPerChannel > 8)
        {
            info = default;
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        if (options.ApplyOrientation)
        {
            TryApplyOrientation(ref allocated, ref sourceInfo, data);
        }

        info = sourceInfo;
        if (options.PixelFormat == PixelFormat.Rgba32)
        {
            if (!DestinationGuard.Ensure(destination, destinationStride, sourceInfo.Width, sourceInfo.Height, out error))
            {
                return false;
            }

            var sourceStride = sourceInfo.Width * 4;
            for (var row = 0; row < sourceInfo.Height; row++)
            {
                allocated.AsSpan(row * sourceStride, sourceStride)
                    .CopyTo(destination.Slice(row * destinationStride, sourceStride));
            }

            error = DecodeError.None;
            return true;
        }

        return TryConvertInto(allocated, sourceInfo, destination, destinationStride, options.PixelFormat, out error);
    }

    /// <summary>
    /// 按 EXIF Orientation 重排整幅 RGBA8 像素，并同步宽高（5..8 互换）。
    /// 只对 JPEG 生效；TIFF 的 Orientation 2..8 在解析阶段即被拒绝（format-scope 2.1），
    /// 其余格式 Orientation 恒为 1。
    /// 元数据损坏或方向为 1 时不做任何事——方向错误比解码失败代价小。
    /// </summary>
    private static void TryApplyOrientation(ref byte[] pixels, ref ImageInfo info, ReadOnlySpan<byte> data)
    {
        var orientation = info.Format == ImageFormat.Jpeg ? JpegMetadata.ReadOrientation(data) : 1;

        if (orientation is < 2 or > 8) return;

        var swaps = OrientationTransform.SwapsAxes(orientation);
        var width = info.Width;
        var height = info.Height;
        var destinationWidth = swaps ? height : width;
        var destinationHeight = swaps ? width : height;

        var rotated = new byte[(long)destinationWidth * destinationHeight * 4];
        OrientationTransform.Apply(pixels, width * 4, rotated, destinationWidth * 4, width, height, 4, orientation);

        pixels = rotated;
        info = new ImageInfo(info.Format, destinationWidth, destinationHeight, info.BitsPerChannel, info.HasAlpha, info.IsInterlaced);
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

        if (!TryDecodeCore(data, default, 0, DecodeMode.DecodeAllocate, options, out var result)) return Fail(result, out info, out error);
        info = result.Info;
        error = result.Error;
        var source = result.AllocatedRgba!;

        // 16 位源请求 16 位布局：显式拒绝，理由同 TryDecodeInto。
        if (PixelFormatInfo.Is16Bit(options.PixelFormat) && info.BitsPerChannel > 8)
        {
            rgba = [];
            info = default;
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        if (options.ApplyOrientation)
        {
            TryApplyOrientation(ref source, ref info, data);
        }

        if (options.PixelFormat == PixelFormat.Rgba32)
        {
            rgba = source;
            return true;
        }

        rgba = ConvertAllocate(source, info, options.PixelFormat);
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

    /// <summary>把 RGBA8 源转换到目标布局；容量按目标 bpp 校验（ADR-016）。</summary>
    private static bool TryConvertInto(byte[] rgba, ImageInfo info, Span<byte> destination, int destinationStride, PixelFormat format, out DecodeError error)
    {
        var bpp = GetBytesPerPixel(format);
        if (bpp == 0)
        {
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        if (!DestinationGuard.Ensure(destination, destinationStride, info.Width, info.Height, bpp, out error))
        {
            return false;
        }

        var source = rgba.AsSpan();
        var sourceStride = info.Width * 4;
        switch (format)
        {
            case PixelFormat.Bgra32:
                PixelOps.RgbaToBgra(source, sourceStride, destination, destinationStride, info.Width, info.Height);
                break;
            case PixelFormat.Rgb24:
                PixelOps.RgbaToRgb(source, sourceStride, destination, destinationStride, info.Width, info.Height);
                break;
            case PixelFormat.Bgr24:
                PixelOps.RgbaToBgr(source, sourceStride, destination, destinationStride, info.Width, info.Height);
                break;
            case PixelFormat.Gray8:
                PixelOps.RgbaToGray(source, sourceStride, destination, destinationStride, info.Width, info.Height);
                break;
            case PixelFormat.Rgba64:
                PixelOps.RgbaToRgba64(source, sourceStride, destination, destinationStride, info.Width, info.Height);
                break;
            case PixelFormat.Rgb48:
                PixelOps.RgbaToRgb48(source, sourceStride, destination, destinationStride, info.Width, info.Height);
                break;
            case PixelFormat.Gray16:
                PixelOps.RgbaToGray16(source, sourceStride, destination, destinationStride, info.Width, info.Height);
                break;
        }

        error = DecodeError.None;
        return true;
    }

    private static byte[] ConvertAllocate(byte[] rgba, ImageInfo info, PixelFormat format)
    {
        var bpp = GetBytesPerPixel(format);
        var target = new byte[(long)info.Width * info.Height * bpp];
        TryConvertInto(rgba, info, target, info.Width * bpp, format, out _);
        return target;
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
