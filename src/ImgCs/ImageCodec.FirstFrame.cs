// 首帧/首图统一入口（ADR-036）：静态图与 TryDecode 一致；多页 TIFF 第 0 页；动画 WebP 只解首个 ANMF。
using ImgCs.Codecs.Webp;
using ImgCs.Core;
using ImgCs.Primitives.Pixels;

namespace ImgCs;

public static partial class ImageCodec
{
    /// <summary>
    /// 解码首个可显示图像（ADR-036）。静态图等价于 <see cref="TryDecode"/>；
    /// 多页 TIFF 解码第 0 页；GIF / APNG 与动画 WebP 解码首帧（合成到画布）。
    /// </summary>
    /// <remarks>
    /// 本入口显式选择首帧，不改变 <see cref="TryDecode"/> 对多页 TIFF 与动画 WebP 返回
    /// <see cref="DecodeError.UnsupportedFeature"/> 的契约（ADR-027 §5、ADR-032）。
    /// 动画 WebP 只解析并解码首个 ANMF，不解码也不校验后续帧；返回的头信息中
    /// <see cref="ImageInfo.FrameCount"/> 仍报告容器声明的总帧数。
    /// </remarks>
    public static bool TryDecodeFirstFrame(
        ReadOnlySpan<byte> data,
        out byte[] rgba,
        out ImageInfo info,
        out DecodeError error,
        in DecodeOptions options = default)
    {
        rgba = [];
        if (GetBytesPerPixel(options.PixelFormat) == 0)
        {
            info = default;
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        if (!options.IsInputLengthValid(data.Length))
        {
            info = default;
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        if (data.IsEmpty)
        {
            info = default;
            error = DecodeError.Truncated;
            return false;
        }

        var format = FormatDetector.Detect(data);
        if (format == ImageFormat.Unknown)
        {
            info = default;
            error = DecodeError.InvalidSignature;
            return false;
        }

        if (options.CancellationToken.IsCancellationRequested)
        {
            info = default;
            error = DecodeError.Cancelled;
            return false;
        }

        if (format == ImageFormat.Tiff)
        {
            // 与 TryDecode 口径一致：非 PNG 的 16 位源请求 16 位布局返回 UnsupportedFeature（ADR-022）。
            if (PixelFormatInfo.Is16Bit(options.PixelFormat) && RejectsHighDepthSource(data, options))
            {
                info = default;
                error = DecodeError.UnsupportedFeature;
                return false;
            }

            return TryDecodeTiffFirstPageAllocated(data, out rgba, out info, out error, options);
        }

        if (format == ImageFormat.Webp)
        {
            if (WebpFrameReader.TryDecodeFirstFrame(data, options, out var framePixels, out var frameInfo, out var frameError))
            {
                return TryFinishWebpFirstFrameAllocated(data, framePixels, frameInfo, out rgba, out info, out error, options);
            }

            if (frameError != DecodeError.UnsupportedFeature)
            {
                info = default;
                error = frameError;
                return false;
            }
        }

        return TryDecode(data, out rgba, out info, out error, options);
    }

    /// <summary>
    /// 解码首个可显示图像到调用方缓冲（ADR-036）。语义同 <see cref="TryDecodeFirstFrame"/>；
    /// 目标容量不足返回 <see cref="DecodeError.DestinationTooSmall"/>。
    /// </summary>
    public static bool TryDecodeFirstFrameInto(
        ReadOnlySpan<byte> data,
        Span<byte> destination,
        int destinationStride,
        out ImageInfo info,
        out DecodeError error,
        in DecodeOptions options = default)
    {
        info = default;
        if (GetBytesPerPixel(options.PixelFormat) == 0)
        {
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        if (!options.IsInputLengthValid(data.Length))
        {
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        if (data.IsEmpty)
        {
            error = DecodeError.Truncated;
            return false;
        }

        var format = FormatDetector.Detect(data);
        if (format == ImageFormat.Unknown)
        {
            error = DecodeError.InvalidSignature;
            return false;
        }

        if (options.CancellationToken.IsCancellationRequested)
        {
            error = DecodeError.Cancelled;
            return false;
        }

        if (format == ImageFormat.Tiff)
        {
            if (PixelFormatInfo.Is16Bit(options.PixelFormat) && RejectsHighDepthSource(data, options))
            {
                error = DecodeError.UnsupportedFeature;
                return false;
            }

            return TryDecodePage(data, 0, destination, destinationStride, out info, out error, options);
        }

        if (format == ImageFormat.Webp)
        {
            if (WebpFrameReader.TryDecodeFirstFrame(data, options, out var framePixels, out var frameInfo, out var frameError))
            {
                return TryFinishWebpFirstFrameInto(data, framePixels, frameInfo, destination, destinationStride, out info, out error, options);
            }

            if (frameError != DecodeError.UnsupportedFeature)
            {
                error = frameError;
                return false;
            }
        }

        return TryDecodeInto(data, destination, destinationStride, out info, out error, options);
    }

    private static bool TryDecodeTiffFirstPageAllocated(
        ReadOnlySpan<byte> data,
        out byte[] rgba,
        out ImageInfo info,
        out DecodeError error,
        in DecodeOptions options)
    {
        rgba = [];
        info = default;
        if (!TryReadPageInfo(data, 0, out var pageInfo, out error, options)) return false;

        var bpp = GetBytesPerPixel(options.PixelFormat);
        if (bpp == 0)
        {
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        var length = (long)pageInfo.Width * pageInfo.Height * bpp;
        if (length > int.MaxValue)
        {
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        var target = GC.AllocateUninitializedArray<byte>((int)length);
        if (!TryDecodePage(data, 0, target, pageInfo.Width * bpp, out info, out error, options)) return false;

        rgba = target;
        return true;
    }

    private static bool TryFinishWebpFirstFrameAllocated(
        ReadOnlySpan<byte> data,
        byte[] framePixels,
        ImageInfo frameInfo,
        out byte[] rgba,
        out ImageInfo info,
        out DecodeError error,
        in DecodeOptions options)
    {
        rgba = [];
        info = frameInfo;
        error = DecodeError.None;

        if (ShouldApplyOrientation(data, options))
        {
            FacadePost.ApplyOrientation(ref framePixels, ref info);
        }

        if (options.PixelFormat == PixelFormat.Rgba32)
        {
            rgba = framePixels;
            return true;
        }

        rgba = FacadePost.ConvertAllocate(framePixels, info, options.PixelFormat);
        return true;
    }

    private static bool TryFinishWebpFirstFrameInto(
        ReadOnlySpan<byte> data,
        byte[] framePixels,
        ImageInfo frameInfo,
        Span<byte> destination,
        int destinationStride,
        out ImageInfo info,
        out DecodeError error,
        in DecodeOptions options)
    {
        info = default;
        var bpp = GetBytesPerPixel(options.PixelFormat);
        var outputInfo = ResolveOutputInfo(data, frameInfo, options);
        if (!DestinationGuard.Ensure(destination, destinationStride, outputInfo.Width, outputInfo.Height, bpp, out error))
        {
            return false;
        }

        info = frameInfo;
        if (ShouldApplyOrientation(data, options))
        {
            return FacadePost.ApplyOrientationInto(framePixels, ref info, destination, destinationStride, options.PixelFormat, out error);
        }

        return FacadePost.ConvertLayout(framePixels, frameInfo, destination, destinationStride, options.PixelFormat, out error);
    }
}
