using ImgCs.Primitives.Pixels;

namespace ImgCs.Imaging;

/// <summary>逐像素滤镜：灰度、反色、棕褐、亮度、对比度、饱和度、Gamma、色相、通道增益、着色、不透明度、S 曲线。</summary>
public static partial class ImageOps
{
    /// <summary>灰度化：BT.601 亮度写入 RGB 三通道，alpha 不变。</summary>
    public static bool Grayscale(
        ReadOnlySpan<byte> source,
        int sourceWidth,
        int sourceHeight,
        int sourceStride,
        Span<byte> destination,
        int destinationStride,
        PixelFormat format,
        out ProcessingError error)
    {
        if (!EnsureFilterBuffers(source, sourceWidth, sourceHeight, sourceStride, destination, destinationStride, format, out var layout, out error)) return false;
        if (format == PixelFormat.Rgba32)
        {
            Filters.GrayscaleRgba32(source, sourceStride, destination, destinationStride, sourceWidth, sourceHeight);
        }
        else
        {
            Filters.Grayscale(source, sourceStride, destination, destinationStride, sourceWidth, sourceHeight, layout);
        }

        return true;
    }

    /// <summary>反色：RGB 取 255 减，alpha 不变。</summary>
    public static bool Invert(
        ReadOnlySpan<byte> source,
        int sourceWidth,
        int sourceHeight,
        int sourceStride,
        Span<byte> destination,
        int destinationStride,
        PixelFormat format,
        out ProcessingError error)
    {
        if (!EnsureFilterBuffers(source, sourceWidth, sourceHeight, sourceStride, destination, destinationStride, format, out var layout, out error)) return false;
        if (format == PixelFormat.Rgba32)
        {
            Filters.InvertRgba32(source, sourceStride, destination, destinationStride, sourceWidth, sourceHeight);
        }
        else
        {
            Filters.Invert(source, sourceStride, destination, destinationStride, sourceWidth, sourceHeight, layout);
        }

        return true;
    }

    /// <summary>棕褐色效果。</summary>
    public static bool Sepia(
        ReadOnlySpan<byte> source,
        int sourceWidth,
        int sourceHeight,
        int sourceStride,
        Span<byte> destination,
        int destinationStride,
        PixelFormat format,
        out ProcessingError error)
    {
        if (!EnsureFilterBuffers(source, sourceWidth, sourceHeight, sourceStride, destination, destinationStride, format, out var layout, out error)) return false;
        if (!layout.IsColor)
        {
            error = ProcessingError.UnsupportedFeature;
            return false;
        }

        if (format == PixelFormat.Rgba32)
        {
            Filters.SepiaRgba32(source, sourceStride, destination, destinationStride, sourceWidth, sourceHeight);
        }
        else
        {
            Filters.Sepia(source, sourceStride, destination, destinationStride, sourceWidth, sourceHeight, layout);
        }

        return true;
    }

    /// <summary>亮度调整，百分比 -100 至 100。</summary>
    public static bool Brightness(
        ReadOnlySpan<byte> source,
        int sourceWidth,
        int sourceHeight,
        int sourceStride,
        Span<byte> destination,
        int destinationStride,
        PixelFormat format,
        in BrightnessOptions options,
        out ProcessingError error)
    {
        if (!IsPercentValid(options.Percent))
        {
            error = ProcessingError.InvalidArgument;
            return false;
        }

        if (!EnsureFilterBuffers(source, sourceWidth, sourceHeight, sourceStride, destination, destinationStride, format, out var layout, out error)) return false;
        if (format == PixelFormat.Rgba32)
        {
            Filters.BrightnessRgba32(source, sourceStride, destination, destinationStride, sourceWidth, sourceHeight, options.Percent);
        }
        else
        {
            Filters.Brightness(source, sourceStride, destination, destinationStride, sourceWidth, sourceHeight, options.Percent, layout);
        }

        return true;
    }

    /// <summary>对比度调整，百分比 -100 至 100。</summary>
    public static bool Contrast(
        ReadOnlySpan<byte> source,
        int sourceWidth,
        int sourceHeight,
        int sourceStride,
        Span<byte> destination,
        int destinationStride,
        PixelFormat format,
        in ContrastOptions options,
        out ProcessingError error)
    {
        if (!IsPercentValid(options.Percent))
        {
            error = ProcessingError.InvalidArgument;
            return false;
        }

        if (!EnsureFilterBuffers(source, sourceWidth, sourceHeight, sourceStride, destination, destinationStride, format, out var layout, out error)) return false;
        if (format == PixelFormat.Rgba32)
        {
            Filters.ContrastRgba32(source, sourceStride, destination, destinationStride, sourceWidth, sourceHeight, options.Percent);
        }
        else
        {
            Filters.Contrast(source, sourceStride, destination, destinationStride, sourceWidth, sourceHeight, options.Percent, layout);
        }

        return true;
    }

    /// <summary>饱和度调整，百分比 -100 至 100。灰度布局无饱和度概念。</summary>
    public static bool Saturation(
        ReadOnlySpan<byte> source,
        int sourceWidth,
        int sourceHeight,
        int sourceStride,
        Span<byte> destination,
        int destinationStride,
        PixelFormat format,
        in SaturationOptions options,
        out ProcessingError error)
    {
        if (!IsPercentValid(options.Percent))
        {
            error = ProcessingError.InvalidArgument;
            return false;
        }

        if (!EnsureFilterBuffers(source, sourceWidth, sourceHeight, sourceStride, destination, destinationStride, format, out var layout, out error)) return false;
        if (!layout.IsColor)
        {
            error = ProcessingError.UnsupportedFeature;
            return false;
        }

        if (format == PixelFormat.Rgba32)
        {
            Filters.SaturationRgba32(source, sourceStride, destination, destinationStride, sourceWidth, sourceHeight, options.Percent);
        }
        else
        {
            Filters.Saturation(source, sourceStride, destination, destinationStride, sourceWidth, sourceHeight, options.Percent, layout);
        }

        return true;
    }

    /// <summary>Gamma 校正，gamma 范围 0.1 至 10。</summary>
    public static bool Gamma(
        ReadOnlySpan<byte> source,
        int sourceWidth,
        int sourceHeight,
        int sourceStride,
        Span<byte> destination,
        int destinationStride,
        PixelFormat format,
        in GammaOptions options,
        out ProcessingError error)
    {
        var gamma = options.Gamma;
        if (gamma < 0.1 || gamma > 10.0 || double.IsNaN(gamma))
        {
            error = ProcessingError.InvalidArgument;
            return false;
        }

        if (!EnsureFilterBuffers(source, sourceWidth, sourceHeight, sourceStride, destination, destinationStride, format, out var layout, out error)) return false;
        if (format == PixelFormat.Rgba32)
        {
            Filters.GammaRgba32(source, sourceStride, destination, destinationStride, sourceWidth, sourceHeight, gamma);
        }
        else
        {
            Filters.Gamma(source, sourceStride, destination, destinationStride, sourceWidth, sourceHeight, gamma, layout);
        }

        return true;
    }

    /// <summary>色相旋转，角度 -180 至 180。灰度布局无色彩概念。</summary>
    public static bool Hue(
        ReadOnlySpan<byte> source,
        int sourceWidth,
        int sourceHeight,
        int sourceStride,
        Span<byte> destination,
        int destinationStride,
        PixelFormat format,
        in HueOptions options,
        out ProcessingError error)
    {
        var degrees = options.Degrees;
        if (degrees < -180.0 || degrees > 180.0 || double.IsNaN(degrees))
        {
            error = ProcessingError.InvalidArgument;
            return false;
        }

        if (!EnsureFilterBuffers(source, sourceWidth, sourceHeight, sourceStride, destination, destinationStride, format, out var layout, out error)) return false;
        if (!layout.IsColor)
        {
            error = ProcessingError.UnsupportedFeature;
            return false;
        }

        if (format == PixelFormat.Rgba32)
        {
            Filters.HueRgba32(source, sourceStride, destination, destinationStride, sourceWidth, sourceHeight, degrees);
        }
        else
        {
            Filters.Hue(source, sourceStride, destination, destinationStride, sourceWidth, sourceHeight, degrees, layout);
        }

        return true;
    }

    /// <summary>三通道独立增益，各 -100 至 100。灰度布局无色彩概念。</summary>
    public static bool ColorBalance(
        ReadOnlySpan<byte> source,
        int sourceWidth,
        int sourceHeight,
        int sourceStride,
        Span<byte> destination,
        int destinationStride,
        PixelFormat format,
        in ColorBalanceOptions options,
        out ProcessingError error)
    {
        if (!IsPercentValid(options.Red) || !IsPercentValid(options.Green) || !IsPercentValid(options.Blue))
        {
            error = ProcessingError.InvalidArgument;
            return false;
        }

        if (!EnsureFilterBuffers(source, sourceWidth, sourceHeight, sourceStride, destination, destinationStride, format, out var layout, out error)) return false;
        if (!layout.IsColor)
        {
            error = ProcessingError.UnsupportedFeature;
            return false;
        }

        if (format == PixelFormat.Rgba32)
        {
            Filters.ColorBalanceRgba32(source, sourceStride, destination, destinationStride, sourceWidth, sourceHeight, options.Red, options.Green, options.Blue);
        }
        else
        {
            Filters.ColorBalance(source, sourceStride, destination, destinationStride, sourceWidth, sourceHeight, options.Red, options.Green, options.Blue, layout);
        }

        return true;
    }

    /// <summary>着色：按给定色相与饱和度给灰度图上色。灰度布局无色彩概念。</summary>
    public static bool Colorize(
        ReadOnlySpan<byte> source,
        int sourceWidth,
        int sourceHeight,
        int sourceStride,
        Span<byte> destination,
        int destinationStride,
        PixelFormat format,
        in ColorizeOptions options,
        out ProcessingError error)
    {
        var hue = options.Hue;
        var saturation = options.Saturation;
        if (hue < -360.0 || hue > 360.0 || double.IsNaN(hue)
            || saturation < 0.0 || saturation > 1.0 || double.IsNaN(saturation))
        {
            error = ProcessingError.InvalidArgument;
            return false;
        }

        if (!EnsureFilterBuffers(source, sourceWidth, sourceHeight, sourceStride, destination, destinationStride, format, out var layout, out error)) return false;
        if (!layout.IsColor)
        {
            error = ProcessingError.UnsupportedFeature;
            return false;
        }

        if (format == PixelFormat.Rgba32)
        {
            Filters.ColorizeRgba32(source, sourceStride, destination, destinationStride, sourceWidth, sourceHeight, hue, saturation);
        }
        else
        {
            Filters.Colorize(source, sourceStride, destination, destinationStride, sourceWidth, sourceHeight, hue, saturation, layout);
        }

        return true;
    }
}
