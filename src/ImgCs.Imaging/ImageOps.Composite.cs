using ImgCs.Primitives.Pixels;

namespace ImgCs.Imaging;

/// <summary>卷积、合成与曲线调整：高斯模糊、反锐化掩模、像素化、图层混合、遮罩、不透明度、S 曲线。</summary>
public static partial class ImageOps
{
    /// <summary>高斯模糊：可分离两趟卷积，sigma 范围 0.1 至 50。</summary>
    public static bool GaussianBlur(
        in ImageView image,
        Span<byte> destination,
        int destinationStride,
        in GaussianBlurOptions options,
        out ProcessingError error)
    {
        if (!EnsureFilterBuffers(image, destination, destinationStride, out var layout, out error)) return false;
        var (source, sourceWidth, sourceHeight, sourceStride) = image;
        var format = image.Format;
        if (!Convolution.TryBuildKernel(options.Sigma, out var radius, out var weights))
        {
            error = ProcessingError.InvalidArgument;
            return false;
        }

        Convolution.Blur(source, sourceStride, destination, destinationStride, sourceWidth, sourceHeight, layout, radius, weights);
        return true;
    }

    /// <summary>反锐化掩模：原图 + amount×(原图−高斯模糊)，threshold 抑制低反差区域。</summary>
    public static bool UnsharpMask(
        in ImageView image,
        Span<byte> destination,
        int destinationStride,
        in UnsharpMaskOptions options,
        out ProcessingError error)
    {
        var amount = options.Amount;
        var threshold = options.Threshold;
        if (amount is < 0 or > 500 || threshold is < 0 or > 255)
        {
            error = ProcessingError.InvalidArgument;
            return false;
        }

        if (!EnsureFilterBuffers(image, destination, destinationStride, out var layout, out error)) return false;
        var (source, sourceWidth, sourceHeight, sourceStride) = image;
        var format = image.Format;
        if (!Convolution.TryBuildKernel(options.Sigma, out var radius, out var weights))
        {
            error = ProcessingError.InvalidArgument;
            return false;
        }

        Convolution.UnsharpMask(source, sourceStride, destination, destinationStride, sourceWidth, sourceHeight, layout, radius, weights, amount, threshold);
        return true;
    }

    /// <summary>像素化：块内取平均后填满整块，blockSize 为 1 时恒等。</summary>
    public static bool Pixelate(
        in ImageView image,
        Span<byte> destination,
        int destinationStride,
        in PixelateOptions options,
        out ProcessingError error)
    {
        if (options.BlockSize is < 1 or > 256)
        {
            error = ProcessingError.InvalidArgument;
            return false;
        }

        if (!EnsureFilterBuffers(image, destination, destinationStride, out var layout, out error)) return false;
        var (source, sourceWidth, sourceHeight, sourceStride) = image;
        var format = image.Format;
        Compositing.Pixelate(source, sourceStride, destination, destinationStride, sourceWidth, sourceHeight, options.BlockSize, layout);
        return true;
    }

    /// <summary>
    /// 图层混合：<paramref name="overlay"/> 为上层，须与 source 同尺寸同布局。
    /// 四种模式 Normal/Multiply/Screen/Overlay，不透明度 0 至 100。
    /// </summary>
    public static bool Overlay(
        in ImageView image,
        ReadOnlySpan<byte> overlay,
        int overlayStride,
        Span<byte> destination,
        int destinationStride,
        in OverlayOptions options,
        out ProcessingError error)
    {
        if (options.Opacity is < 0 or > 100 || options.Mode > BlendMode.Overlay)
        {
            error = ProcessingError.InvalidArgument;
            return false;
        }

        if (!EnsureFilterBuffers(image, destination, destinationStride, out var layout, out error)) return false;
        var (source, sourceWidth, sourceHeight, sourceStride) = image;

        // ADR-027：上层布局可显式声明（null = 与源相同）；显式声明时只接受 4 字节通道布局。
        var overlayFormat = options.OverlayFormat;
        PixelFormatInfo.Layout overlayLayout;
        if (overlayFormat is null)
        {
            overlayLayout = layout;
        }
        else if (overlayFormat is PixelFormat.Rgba32 or PixelFormat.Bgra32)
        {
            overlayLayout = PixelFormatInfo.Describe(overlayFormat.Value);
        }
        else
        {
            error = ProcessingError.InvalidArgument;
            return false;
        }

        if (!Ensure(overlay, sourceWidth, sourceHeight, overlayStride, overlayLayout.BytesPerPixel, out error)) return false;

        Compositing.Blend(source, sourceStride, overlay, overlayStride, destination, destinationStride, sourceWidth, sourceHeight, options.Mode, options.Opacity, layout, overlayLayout);
        return true;
    }

    /// <summary>
    /// 遮罩：<paramref name="mask"/> 须与 source 同尺寸同布局，按 alpha 或亮度决定两层的混合比例。
    /// 遮罩全白保留 source，全黑保留遮罩层内容。
    /// </summary>
    public static bool Mask(
        in ImageView image,
        ReadOnlySpan<byte> mask,
        int maskStride,
        Span<byte> destination,
        int destinationStride,
        in MaskOptions options,
        out ProcessingError error)
    {
        if (options.Opacity is < 0 or > 100 || options.Source > MaskSource.Luminance)
        {
            error = ProcessingError.InvalidArgument;
            return false;
        }

        if (!EnsureFilterBuffers(image, destination, destinationStride, out var layout, out error)) return false;
        var (source, sourceWidth, sourceHeight, sourceStride) = image;

        // ADR-027：遮罩布局可显式声明（null = 与源相同）；显式声明时只接受 4 字节通道布局。
        var maskFormat = options.MaskFormat;
        PixelFormatInfo.Layout maskLayout;
        if (maskFormat is null)
        {
            maskLayout = layout;
        }
        else if (maskFormat is PixelFormat.Rgba32 or PixelFormat.Bgra32)
        {
            maskLayout = PixelFormatInfo.Describe(maskFormat.Value);
        }
        else
        {
            error = ProcessingError.InvalidArgument;
            return false;
        }

        if (!Ensure(mask, sourceWidth, sourceHeight, maskStride, maskLayout.BytesPerPixel, out error)) return false;

        // alpha 遮罩在无 alpha 存储位的布局上无意义。
        if (options.Source == MaskSource.Alpha && !layout.HasAlpha)
        {
            error = ProcessingError.UnsupportedFeature;
            return false;
        }

        Compositing.ApplyMask(source, sourceStride, mask, maskStride, destination, destinationStride, sourceWidth, sourceHeight, options.Source, options.Opacity, layout, maskLayout);
        return true;
    }

    /// <summary>不透明度，百分比 0 至 100。无 alpha 存储位的布局返回 UnsupportedFeature。</summary>
    public static bool Opacity(
        in ImageView image,
        Span<byte> destination,
        int destinationStride,
        in OpacityOptions options,
        out ProcessingError error)
    {
        if (options.Percent is < 0 or > 100)
        {
            error = ProcessingError.InvalidArgument;
            return false;
        }

        if (!EnsureFilterBuffers(image, destination, destinationStride, out var layout, out error)) return false;
        var (source, sourceWidth, sourceHeight, sourceStride) = image;
        var format = image.Format;
        if (!layout.HasAlpha)
        {
            error = ProcessingError.UnsupportedFeature;
            return false;
        }

        if (format == PixelFormat.Rgba32)
        {
            Filters.OpacityRgba32(source, sourceStride, destination, destinationStride, sourceWidth, sourceHeight, options.Percent);
        }
        else
        {
            Filters.Opacity(source, sourceStride, destination, destinationStride, sourceWidth, sourceHeight, options.Percent, layout);
        }

        return true;
    }

    /// <summary>S 曲线调整：contrast 控制陡度（0.1 至 20），midpoint 控制拐点（0 至 1）。</summary>
    public static bool Sigmoid(
        in ImageView image,
        Span<byte> destination,
        int destinationStride,
        in SigmoidOptions options,
        out ProcessingError error)
    {
        var contrast = options.Contrast;
        var midpoint = options.Midpoint;
        if (contrast < 0.1 || contrast > 20.0 || double.IsNaN(contrast)
            || midpoint < 0.0 || midpoint > 1.0 || double.IsNaN(midpoint))
        {
            error = ProcessingError.InvalidArgument;
            return false;
        }

        if (!EnsureFilterBuffers(image, destination, destinationStride, out var layout, out error)) return false;
        var (source, sourceWidth, sourceHeight, sourceStride) = image;
        var format = image.Format;
        if (format == PixelFormat.Rgba32)
        {
            Filters.SigmoidRgba32(source, sourceStride, destination, destinationStride, sourceWidth, sourceHeight, contrast, midpoint);
        }
        else
        {
            Filters.Sigmoid(source, sourceStride, destination, destinationStride, sourceWidth, sourceHeight, contrast, midpoint, layout);
        }

        return true;
    }
}
