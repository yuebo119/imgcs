using ImgCs.Primitives.Memory;
using ImgCs.Primitives.Pixels;

namespace ImgCs.Imaging;

/// <summary>RGBA8 几何处理门面。所有方法写调用方缓冲，可恢复失败返回 false 并写错误码。</summary>
public static class ImageOps
{
    private const int MaxPixelCount = 100_000_000;

    /// <summary>任意宽高缩放。</summary>
    public static bool Resize(
        ReadOnlySpan<byte> source,
        int sourceWidth,
        int sourceHeight,
        int sourceStride,
        Span<byte> destination,
        int destinationWidth,
        int destinationHeight,
        int destinationStride,
        in ResizeOptions options,
        out ProcessingError error)
    {
        if (sourceWidth == destinationWidth && sourceHeight == destinationHeight)
        {
            if (!Ensure(source, sourceWidth, sourceHeight, sourceStride, out error))
            {
                return false;
            }

            if (!Ensure(destination, destinationWidth, destinationHeight, destinationStride, out error))
            {
                return false;
            }

            for (var y = 0; y < sourceHeight; y++)
            {
                source.Slice(y * sourceStride, sourceWidth * 4)
                    .CopyTo(destination.Slice(y * destinationStride, destinationWidth * 4));
            }

            error = ProcessingError.None;
            return true;
        }

        return Resampler.TryResize(
            source, sourceWidth, sourceHeight, sourceStride,
            destination, destinationWidth, destinationHeight, destinationStride,
            options.Resampler,
            out error);
    }

    /// <summary>从源图裁剪矩形到目标。</summary>
    public static bool Crop(
        ReadOnlySpan<byte> source,
        int sourceWidth,
        int sourceHeight,
        int sourceStride,
        int x,
        int y,
        int width,
        int height,
        Span<byte> destination,
        int destinationStride,
        out ProcessingError error)
    {
        if (!Ensure(source, sourceWidth, sourceHeight, sourceStride, out error) ||
            !Ensure(destination, width, height, destinationStride, out error))
        {
            return false;
        }

        if (x < 0 || y < 0 || width <= 0 || height <= 0 || x + width > sourceWidth || y + height > sourceHeight)
        {
            error = ProcessingError.InvalidArgument;
            return false;
        }

        for (var row = 0; row < height; row++)
        {
            source.Slice((y + row) * sourceStride + x * 4, width * 4)
                .CopyTo(destination.Slice(row * destinationStride, width * 4));
        }

        error = ProcessingError.None;
        return true;
    }

    /// <summary>把源图居中放入目标，四周用背景色填充。</summary>
    public static bool Pad(
        ReadOnlySpan<byte> source,
        int sourceWidth,
        int sourceHeight,
        int sourceStride,
        Span<byte> destination,
        int destinationWidth,
        int destinationHeight,
        int destinationStride,
        in PadOptions options,
        out ProcessingError error)
    {
        if (!Ensure(source, sourceWidth, sourceHeight, sourceStride, out error) ||
            !Ensure(destination, destinationWidth, destinationHeight, destinationStride, out error))
        {
            return false;
        }

        var pixel = (uint)(options.Alpha << 24 | options.Blue << 16 | options.Green << 8 | options.Red);
        for (var row = 0; row < destinationHeight; row++)
        {
            var line = destination.Slice(row * destinationStride, destinationWidth * 4);
            for (var x = 0; x < destinationWidth; x++)
            {
                WriteUInt32(line, x * 4, pixel);
            }
        }

        var offsetX = (destinationWidth - sourceWidth) / 2;
        var offsetY = (destinationHeight - sourceHeight) / 2;
        var sourceStartX = Math.Max(0, -offsetX);
        var sourceStartY = Math.Max(0, -offsetY);
        var destinationStartX = Math.Max(0, offsetX);
        var destinationStartY = Math.Max(0, offsetY);
        var copyWidth = Math.Min(sourceWidth - sourceStartX, destinationWidth - destinationStartX);
        var copyHeight = Math.Min(sourceHeight - sourceStartY, destinationHeight - destinationStartY);
        for (var row = 0; row < copyHeight; row++)
        {
            source.Slice((sourceStartY + row) * sourceStride + sourceStartX * 4, copyWidth * 4)
                .CopyTo(destination.Slice((destinationStartY + row) * destinationStride + destinationStartX * 4, copyWidth * 4));
        }

        error = ProcessingError.None;
        return true;
    }

    /// <summary>旋转与翻转。旋转后宽高可能交换。</summary>
    public static bool Transform(
        ReadOnlySpan<byte> source,
        int sourceWidth,
        int sourceHeight,
        int sourceStride,
        Span<byte> destination,
        int destinationStride,
        in TransformOptions options,
        out int destinationWidth,
        out int destinationHeight,
        out ProcessingError error)
    {
        destinationWidth = 0;
        destinationHeight = 0;
        var degrees = options.RotateDegrees;
        if (degrees is not (0 or 90 or 180 or 270))
        {
            error = ProcessingError.InvalidArgument;
            return false;
        }

        if (!Ensure(source, sourceWidth, sourceHeight, sourceStride, out error))
        {
            return false;
        }

        var rotatedWidth = degrees is 90 or 270 ? sourceHeight : sourceWidth;
        var rotatedHeight = degrees is 90 or 270 ? sourceWidth : sourceHeight;
        destinationWidth = rotatedWidth;
        destinationHeight = rotatedHeight;
        if (!Ensure(destination, rotatedWidth, rotatedHeight, destinationStride, out error))
        {
            return false;
        }

        for (var y = 0; y < rotatedHeight; y++)
        {
            var row = destination.Slice(y * destinationStride, rotatedWidth * 4);
            for (var x = 0; x < rotatedWidth; x++)
            {
                var rx = options.FlipHorizontal ? rotatedWidth - 1 - x : x;
                var ry = options.FlipVertical ? rotatedHeight - 1 - y : y;
                var (sx, sy) = degrees switch
                {
                    90 => (ry, sourceHeight - 1 - rx),
                    180 => (sourceWidth - 1 - rx, sourceHeight - 1 - ry),
                    270 => (sourceWidth - 1 - ry, rx),
                    _ => (rx, ry),
                };
                var p = sy * sourceStride + sx * 4;
                row[x * 4] = source[p];
                row[x * 4 + 1] = source[p + 1];
                row[x * 4 + 2] = source[p + 2];
                row[x * 4 + 3] = source[p + 3];
            }
        }

        error = ProcessingError.None;
        return true;
    }

    /// <summary>等比缩略图：不超过给定框，且不放大小图。</summary>
    public static bool Thumbnail(
        ReadOnlySpan<byte> source,
        int sourceWidth,
        int sourceHeight,
        int sourceStride,
        Span<byte> destination,
        int maxWidth,
        int maxHeight,
        int destinationStride,
        in ResizeOptions options,
        out int destinationWidth,
        out int destinationHeight,
        out ProcessingError error)
    {
        destinationWidth = 0;
        destinationHeight = 0;
        if (maxWidth <= 0 || maxHeight <= 0)
        {
            error = ProcessingError.InvalidArgument;
            return false;
        }

        var scale = Math.Min((double)maxWidth / sourceWidth, (double)maxHeight / sourceHeight);
        if (scale > 1)
        {
            scale = 1;
        }

        destinationWidth = Math.Max(1, (int)Math.Round(sourceWidth * scale));
        destinationHeight = Math.Max(1, (int)Math.Round(sourceHeight * scale));
        return Resize(source, sourceWidth, sourceHeight, sourceStride, destination, destinationWidth, destinationHeight, destinationStride, options, out error);
    }

    /// <summary>按目标框语义缩放：Fit/Pad 填充、Fill 裁剪、Crop 居中裁切、Stretch 拉伸。</summary>
    public static bool ResizeToMode(
        ReadOnlySpan<byte> source,
        int sourceWidth,
        int sourceHeight,
        int sourceStride,
        Span<byte> destination,
        int targetWidth,
        int targetHeight,
        int destinationStride,
        ResizeMode mode,
        in ResizeOptions options,
        out int destinationWidth,
        out int destinationHeight,
        out ProcessingError error)
    {
        destinationWidth = targetWidth;
        destinationHeight = targetHeight;
        if (targetWidth <= 0 || targetHeight <= 0)
        {
            error = ProcessingError.InvalidArgument;
            return false;
        }

        if (!Ensure(source, sourceWidth, sourceHeight, sourceStride, out error))
        {
            return false;
        }

        switch (mode)
        {
            case ResizeMode.Stretch:
                return Resize(source, sourceWidth, sourceHeight, sourceStride, destination, targetWidth, targetHeight, destinationStride, options, out error);

            case ResizeMode.Crop:
                return CropToAspect(source, sourceWidth, sourceHeight, sourceStride, destination, destinationStride, targetWidth, targetHeight, out destinationWidth, out destinationHeight, out error);

            case ResizeMode.Fit:
            case ResizeMode.Pad:
                return FitIntoBox(source, sourceWidth, sourceHeight, sourceStride, destination, targetWidth, targetHeight, destinationStride, options, out error);

            case ResizeMode.Fill:
                return FillBox(source, sourceWidth, sourceHeight, sourceStride, destination, targetWidth, targetHeight, destinationStride, options, out error);

            default:
                error = ProcessingError.UnsupportedFeature;
                return false;
        }
    }

    private static bool CropToAspect(
        ReadOnlySpan<byte> source,
        int sourceWidth,
        int sourceHeight,
        int sourceStride,
        Span<byte> destination,
        int destinationStride,
        int targetWidth,
        int targetHeight,
        out int croppedWidth,
        out int croppedHeight,
        out ProcessingError error)
    {
        var aspect = (double)targetWidth / targetHeight;
        if ((double)sourceWidth / sourceHeight > aspect)
        {
            croppedHeight = sourceHeight;
            croppedWidth = Math.Max(1, Math.Min(sourceWidth, (int)Math.Round(sourceHeight * aspect)));
        }
        else
        {
            croppedWidth = sourceWidth;
            croppedHeight = Math.Max(1, Math.Min(sourceHeight, (int)Math.Round(sourceWidth / aspect)));
        }

        var x = (sourceWidth - croppedWidth) / 2;
        var y = (sourceHeight - croppedHeight) / 2;
        return Crop(source, sourceWidth, sourceHeight, sourceStride, x, y, croppedWidth, croppedHeight, destination, destinationStride, out error);
    }

    private static bool FitIntoBox(
        ReadOnlySpan<byte> source,
        int sourceWidth,
        int sourceHeight,
        int sourceStride,
        Span<byte> destination,
        int targetWidth,
        int targetHeight,
        int destinationStride,
        in ResizeOptions options,
        out ProcessingError error)
    {
        var scale = Math.Min((double)targetWidth / sourceWidth, (double)targetHeight / sourceHeight);
        var fitWidth = Math.Max(1, (int)Math.Round(sourceWidth * scale));
        var fitHeight = Math.Max(1, (int)Math.Round(sourceHeight * scale));
        if (fitWidth == targetWidth && fitHeight == targetHeight)
        {
            return Resize(source, sourceWidth, sourceHeight, sourceStride, destination, targetWidth, targetHeight, destinationStride, options, out error);
        }

        var length = (long)fitWidth * fitHeight * 4;
        if (length > int.MaxValue)
        {
            error = ProcessingError.DimensionTooLarge;
            return false;
        }

        var scratch = BufferPool.Rent((int)length, out var temporary);
        try
        {
            if (!Resize(source, sourceWidth, sourceHeight, sourceStride, temporary, fitWidth, fitHeight, fitWidth * 4, options, out error))
            {
                return false;
            }

            return Pad(temporary, fitWidth, fitHeight, fitWidth * 4, destination, targetWidth, targetHeight, destinationStride, PadOptions.Default, out error);
        }
        finally
        {
            BufferPool.Return(scratch);
        }
    }

    private static bool FillBox(
        ReadOnlySpan<byte> source,
        int sourceWidth,
        int sourceHeight,
        int sourceStride,
        Span<byte> destination,
        int targetWidth,
        int targetHeight,
        int destinationStride,
        in ResizeOptions options,
        out ProcessingError error)
    {
        var scale = Math.Max((double)targetWidth / sourceWidth, (double)targetHeight / sourceHeight);
        var fillWidth = Math.Max(targetWidth, (int)Math.Round(sourceWidth * scale));
        var fillHeight = Math.Max(targetHeight, (int)Math.Round(sourceHeight * scale));
        var length = (long)fillWidth * fillHeight * 4;
        if (length > int.MaxValue)
        {
            error = ProcessingError.DimensionTooLarge;
            return false;
        }

        var scratch = BufferPool.Rent((int)length, out var temporary);
        try
        {
            if (!Resize(source, sourceWidth, sourceHeight, sourceStride, temporary, fillWidth, fillHeight, fillWidth * 4, options, out error))
            {
                return false;
            }

            var x = (fillWidth - targetWidth) / 2;
            var y = (fillHeight - targetHeight) / 2;
            return Crop(temporary, fillWidth, fillHeight, fillWidth * 4, x, y, targetWidth, targetHeight, destination, destinationStride, out error);
        }
        finally
        {
            BufferPool.Return(scratch);
        }
    }

    /// <summary>灰度化：BT.601 亮度写入 RGB 三通道，alpha 不变。</summary>
    public static bool Grayscale(
        ReadOnlySpan<byte> source,
        int sourceWidth,
        int sourceHeight,
        int sourceStride,
        Span<byte> destination,
        int destinationStride,
        out ProcessingError error)
    {
        if (!EnsureFilterBuffers(source, sourceWidth, sourceHeight, sourceStride, destination, destinationStride, out error)) return false;
        Filters.Grayscale(source, sourceStride, destination, destinationStride, sourceWidth, sourceHeight);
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
        out ProcessingError error)
    {
        if (!EnsureFilterBuffers(source, sourceWidth, sourceHeight, sourceStride, destination, destinationStride, out error)) return false;
        Filters.Invert(source, sourceStride, destination, destinationStride, sourceWidth, sourceHeight);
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
        out ProcessingError error)
    {
        if (!EnsureFilterBuffers(source, sourceWidth, sourceHeight, sourceStride, destination, destinationStride, out error)) return false;
        Filters.Sepia(source, sourceStride, destination, destinationStride, sourceWidth, sourceHeight);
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
        in BrightnessOptions options,
        out ProcessingError error)
    {
        if (!IsPercentValid(options.Percent))
        {
            error = ProcessingError.InvalidArgument;
            return false;
        }

        if (!EnsureFilterBuffers(source, sourceWidth, sourceHeight, sourceStride, destination, destinationStride, out error)) return false;
        Filters.Brightness(source, sourceStride, destination, destinationStride, sourceWidth, sourceHeight, options.Percent);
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
        in ContrastOptions options,
        out ProcessingError error)
    {
        if (!IsPercentValid(options.Percent))
        {
            error = ProcessingError.InvalidArgument;
            return false;
        }

        if (!EnsureFilterBuffers(source, sourceWidth, sourceHeight, sourceStride, destination, destinationStride, out error)) return false;
        Filters.Contrast(source, sourceStride, destination, destinationStride, sourceWidth, sourceHeight, options.Percent);
        return true;
    }

    /// <summary>饱和度调整，百分比 -100 至 100。</summary>
    public static bool Saturation(
        ReadOnlySpan<byte> source,
        int sourceWidth,
        int sourceHeight,
        int sourceStride,
        Span<byte> destination,
        int destinationStride,
        in SaturationOptions options,
        out ProcessingError error)
    {
        if (!IsPercentValid(options.Percent))
        {
            error = ProcessingError.InvalidArgument;
            return false;
        }

        if (!EnsureFilterBuffers(source, sourceWidth, sourceHeight, sourceStride, destination, destinationStride, out error)) return false;
        Filters.Saturation(source, sourceStride, destination, destinationStride, sourceWidth, sourceHeight, options.Percent);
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
        in GammaOptions options,
        out ProcessingError error)
    {
        var gamma = options.Gamma;
        if (gamma < 0.1 || gamma > 10.0 || double.IsNaN(gamma))
        {
            error = ProcessingError.InvalidArgument;
            return false;
        }

        if (!EnsureFilterBuffers(source, sourceWidth, sourceHeight, sourceStride, destination, destinationStride, out error)) return false;
        Filters.Gamma(source, sourceStride, destination, destinationStride, sourceWidth, sourceHeight, gamma);
        return true;
    }

    /// <summary>计算任意角度旋转后的输出尺寸（源矩形旋转后的外接框）。</summary>
    public static bool GetRotateSize(int sourceWidth, int sourceHeight, in RotateOptions options, out int destinationWidth, out int destinationHeight, out ProcessingError error)
        => Rotator.TryGetSize(sourceWidth, sourceHeight, options.AngleDegrees, out destinationWidth, out destinationHeight, out error);

    /// <summary>任意角度旋转，顺时针为正，框外填充透明；采样支持 Nearest 与 Bilinear。</summary>
    public static bool Rotate(
        ReadOnlySpan<byte> source,
        int sourceWidth,
        int sourceHeight,
        int sourceStride,
        Span<byte> destination,
        int destinationStride,
        in RotateOptions options,
        out int destinationWidth,
        out int destinationHeight,
        out ProcessingError error)
    {
        if (!Ensure(source, sourceWidth, sourceHeight, sourceStride, out error))
        {
            destinationWidth = 0;
            destinationHeight = 0;
            return false;
        }

        return Rotator.TryRotate(
            source, sourceWidth, sourceHeight, sourceStride,
            destination, destinationStride,
            options.AngleDegrees, options.Resampler,
            out destinationWidth, out destinationHeight, out error);
    }

    /// <summary>计算仿射变换后的输出尺寸（变换后外接框）。</summary>
    public static bool GetAffineSize(int sourceWidth, int sourceHeight, in AffineOptions options, out int destinationWidth, out int destinationHeight, out ProcessingError error)
        => AffineTransform.TryGetSize(
            sourceWidth, sourceHeight,
            options.M11, options.M12, options.M21, options.M22, options.OffsetX, options.OffsetY,
            out destinationWidth, out destinationHeight, out error);

    /// <summary>仿射变换，框外填充透明；采样支持 Nearest 与 Bilinear。</summary>
    public static bool Affine(
        ReadOnlySpan<byte> source,
        int sourceWidth,
        int sourceHeight,
        int sourceStride,
        Span<byte> destination,
        int destinationStride,
        in AffineOptions options,
        out int destinationWidth,
        out int destinationHeight,
        out ProcessingError error)
    {
        if (!Ensure(source, sourceWidth, sourceHeight, sourceStride, out error))
        {
            destinationWidth = 0;
            destinationHeight = 0;
            return false;
        }

        return AffineTransform.TryAffine(
            source, sourceWidth, sourceHeight, sourceStride,
            destination, destinationStride,
            options.M11, options.M12, options.M21, options.M22, options.OffsetX, options.OffsetY,
            options.Resampler,
            out destinationWidth, out destinationHeight, out error);
    }

    /// <summary>
    /// 颜色量化：Wu 正交二分生成 ≤ MaxColors 的调色板，可选 Floyd-Steinberg 抖动；
    /// 返回调色板（每 3 字节一色）与逐像素索引。alpha 不参与量化（调用方自行处理透明）。
    /// </summary>
    public static bool Quantize(
        ReadOnlySpan<byte> source,
        int sourceWidth,
        int sourceHeight,
        int sourceStride,
        in QuantizeOptions options,
        out QuantizeResult result,
        out ProcessingError error)
    {
        result = default;
        var status = WuQuantizer.Build(source, sourceWidth, sourceHeight, sourceStride, options.MaxColors, options.Dither, out var quantized);
        if (status != QuantizeStatus.Ok)
        {
            error = status == QuantizeStatus.InvalidArgument ? ProcessingError.InvalidArgument : ProcessingError.DestinationTooSmall;
            return false;
        }

        result = new QuantizeResult(quantized.Palette, quantized.Indices, quantized.ColorCount);
        error = ProcessingError.None;
        return true;
    }

    private static bool EnsureFilterBuffers(
        ReadOnlySpan<byte> source,
        int width,
        int height,
        int sourceStride,
        Span<byte> destination,
        int destinationStride,
        out ProcessingError error)
    {
        if (!Ensure(source, width, height, sourceStride, out error)) return false;
        return Ensure(destination, width, height, destinationStride, out error);
    }

    private static bool IsPercentValid(int percent) => percent is >= -100 and <= 100;

    private static bool Ensure(ReadOnlySpan<byte> pixels, int width, int height, int stride, out ProcessingError error)
    {
        if (width <= 0 || height <= 0 || stride < width * 4)
        {
            error = ProcessingError.InvalidArgument;
            return false;
        }

        if ((long)width * height > MaxPixelCount)
        {
            error = ProcessingError.DimensionTooLarge;
            return false;
        }

        var required = (long)stride * (height - 1) + width * 4L;
        if (pixels.Length < required)
        {
            error = ProcessingError.DestinationTooSmall;
            return false;
        }

        error = ProcessingError.None;
        return true;
    }

    private static void WriteUInt32(Span<byte> destination, int offset, uint value)
    {
        destination[offset] = (byte)value;
        destination[offset + 1] = (byte)(value >> 8);
        destination[offset + 2] = (byte)(value >> 16);
        destination[offset + 3] = (byte)(value >> 24);
    }
}
