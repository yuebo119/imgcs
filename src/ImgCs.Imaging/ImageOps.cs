using ImgCs.Primitives.Memory;
using ImgCs.Primitives.Pixels;

namespace ImgCs.Imaging;

/// <summary>几何处理门面：缩放、裁剪、Pad、旋转翻转、缩略图、目标框模式。所有方法写调用方缓冲，可恢复失败返回 false 并写错误码。</summary>
/// <remarks>
/// 按职责分片：<c>ImageOps.Filters.cs</c>（逐像素滤镜）、<c>ImageOps.Composite.cs</c>（卷积与合成）、
/// <c>ImageOps.Transform.cs</c>（任意角度旋转、仿射、量化）、<c>ImageOps.Helpers.cs</c>（共享校验）。
/// </remarks>
public static partial class ImageOps
{
    /// <summary>任意宽高缩放。</summary>
    public static bool Resize(
        in ImageView image,
        Span<byte> destination,
        int destinationWidth,
        int destinationHeight,
        int destinationStride,
        in ResizeOptions options,
        out ProcessingError error)
    {
        if (!EnsureGeometry(image, out error)) return false;
        var (source, sourceWidth, sourceHeight, sourceStride) = image;
        var bpp = PixelFormatInfo.Describe(image.Format).BytesPerPixel;
        if (sourceWidth == destinationWidth && sourceHeight == destinationHeight)
        {
            if (!EnsureSource(source, sourceWidth, sourceHeight, sourceStride, bpp, out error))
            {
                return false;
            }

            if (!EnsureDestination(destination, destinationWidth, destinationHeight, destinationStride, bpp, out error))
            {
                return false;
            }

            for (var y = 0; y < sourceHeight; y++)
            {
                source.Slice(y * sourceStride, sourceWidth * bpp)
                    .CopyTo(destination.Slice(y * destinationStride, destinationWidth * bpp));
            }

            error = ProcessingError.None;
            return true;
        }

        return Resampler.TryResize(
            source, sourceWidth, sourceHeight, sourceStride,
            destination, destinationWidth, destinationHeight, destinationStride,
            options.Resampler,
            out error,
            options.PremultiplyAlpha,
            bpp);
    }

    /// <summary>从源图裁剪矩形到目标。</summary>
    public static bool Crop(
        in ImageView image,
        int x,
        int y,
        int width,
        int height,
        Span<byte> destination,
        int destinationStride,
        out ProcessingError error)
    {
        if (!EnsureGeometry(image, out error)) return false;
        var (source, sourceWidth, sourceHeight, sourceStride) = image;
        var bpp = PixelFormatInfo.Describe(image.Format).BytesPerPixel;
        if (!EnsureSource(source, sourceWidth, sourceHeight, sourceStride, bpp, out error) ||
            !EnsureDestination(destination, width, height, destinationStride, bpp, out error))
        {
            return false;
        }

        // x + width 的 int 加法在 x 接近 int.MaxValue 时回绕为负而放行（P0-C07），
        // 改为与「允许的最大起点」比较。
        if (x < 0 || y < 0 || width <= 0 || height <= 0 ||
            x > sourceWidth - width || y > sourceHeight - height)
        {
            error = ProcessingError.InvalidArgument;
            return false;
        }

        for (var row = 0; row < height; row++)
        {
            source.Slice((y + row) * sourceStride + x * bpp, width * bpp)
                .CopyTo(destination.Slice(row * destinationStride, width * bpp));
        }

        error = ProcessingError.None;
        return true;
    }

    /// <summary>把源图居中放入目标，四周用背景色填充。</summary>
    public static bool Pad(
        in ImageView image,
        Span<byte> destination,
        int destinationWidth,
        int destinationHeight,
        int destinationStride,
        in PadOptions options,
        out ProcessingError error)
    {
        if (!EnsureGeometry(image, out error)) return false;

        // Pad 的背景色与写出仍是 4 字节内核（ADR-035 IR-06 6c 只扩展 Resize/Crop/Transform）。
        if (image.Format is not (PixelFormat.Rgba32 or PixelFormat.Bgra32))
        {
            error = ProcessingError.UnsupportedFeature;
            return false;
        }

        var (source, sourceWidth, sourceHeight, sourceStride) = image;
        if (!EnsureSource(source, sourceWidth, sourceHeight, sourceStride, out error) ||
            !EnsureDestination(destination, destinationWidth, destinationHeight, destinationStride, out error))
        {
            return false;
        }

        // 通道顺序按布局：几何内核本身通道无关，只有背景色这一处需要知道 R/B 相对位置。
        var pixel = image.Format == PixelFormat.Bgra32
            ? (uint)(options.Alpha << 24 | options.Red << 16 | options.Green << 8 | options.Blue)
            : (uint)(options.Alpha << 24 | options.Blue << 16 | options.Green << 8 | options.Red);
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
        in ImageView image,
        Span<byte> destination,
        int destinationStride,
        in TransformOptions options,
        out int destinationWidth,
        out int destinationHeight,
        out ProcessingError error)
    {
        destinationWidth = 0;
        destinationHeight = 0;
        if (!EnsureGeometry(image, out error)) return false;
        var (source, sourceWidth, sourceHeight, sourceStride) = image;
        var degrees = options.RotateDegrees;
        if (degrees is not (0 or 90 or 180 or 270))
        {
            error = ProcessingError.InvalidArgument;
            return false;
        }

        var bpp = PixelFormatInfo.Describe(image.Format).BytesPerPixel;
        if (!EnsureSource(source, sourceWidth, sourceHeight, sourceStride, bpp, out error))
        {
            return false;
        }

        var rotatedWidth = degrees is 90 or 270 ? sourceHeight : sourceWidth;
        var rotatedHeight = degrees is 90 or 270 ? sourceWidth : sourceHeight;
        destinationWidth = rotatedWidth;
        destinationHeight = rotatedHeight;
        if (!EnsureDestination(destination, rotatedWidth, rotatedHeight, destinationStride, bpp, out error))
        {
            return false;
        }

        for (var y = 0; y < rotatedHeight; y++)
        {
            var row = destination.Slice(y * destinationStride, rotatedWidth * bpp);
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
                var p = sy * sourceStride + sx * bpp;
                for (var c = 0; c < bpp; c++)
                {
                    row[x * bpp + c] = source[p + c];
                }
            }
        }

        error = ProcessingError.None;
        return true;
    }

    /// <summary>等比缩略图：不超过给定框，且不放大小图。</summary>
    public static bool Thumbnail(
        in ImageView image,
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
        if (!EnsureGeometry(image, out error)) return false;
        var (source, sourceWidth, sourceHeight, sourceStride) = image;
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
        return Resize(image, destination, destinationWidth, destinationHeight, destinationStride, options, out error);
    }

    /// <summary>按目标框语义缩放：Fit/Pad 填充、Fill 裁剪、Crop 居中裁切、Stretch 拉伸。</summary>
    public static bool ResizeToMode(
        in ImageView image,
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
        if (!EnsureGeometry(image, out error)) return false;
        var (source, sourceWidth, sourceHeight, sourceStride) = image;
        if (targetWidth <= 0 || targetHeight <= 0)
        {
            error = ProcessingError.InvalidArgument;
            return false;
        }

        // TP09：源校验按布局 bpp（默认重载固定 4 会误拒 Rgb24/Gray8 源）。
        var sourceBppEarly = PixelFormatInfo.Describe(image.Format).BytesPerPixel;
        if (!EnsureSource(source, sourceWidth, sourceHeight, sourceStride, sourceBppEarly, out error))
        {
            return false;
        }

        switch (mode)
        {
            case ResizeMode.Stretch:
                return Resize(image, destination, targetWidth, targetHeight, destinationStride, options, out error);

            case ResizeMode.Crop:
            {
                // 按目标宽高比居中裁剪，再缩放到目标（ADR-027）：四个 mode 的输出都写满 target。
                // 裁剪用原 span 的偏移视图，无整幅拷贝；只裁不缩的能力由 Crop 覆盖。
                var aspect = (double)targetWidth / targetHeight;
                int cropWidth, cropHeight;
                if ((double)sourceWidth / sourceHeight > aspect)
                {
                    cropHeight = sourceHeight;
                    cropWidth = Math.Max(1, Math.Min(sourceWidth, (int)Math.Round(sourceHeight * aspect)));
                }
                else
                {
                    cropWidth = sourceWidth;
                    cropHeight = Math.Max(1, Math.Min(sourceHeight, (int)Math.Round(sourceWidth / aspect)));
                }

                var cropX = (sourceWidth - cropWidth) / 2;
                var cropY = (sourceHeight - cropHeight) / 2;
                var sourceBpp = sourceBppEarly;
                var cropped = new ImageView(
                    source.Slice((cropY * sourceStride) + (cropX * sourceBpp)),
                    cropWidth,
                    cropHeight,
                    sourceStride,
                    image.Format);
                return Resize(cropped, destination, targetWidth, targetHeight, destinationStride, options, out error);
            }

            case ResizeMode.Fit:
                return FitIntoBox(image, destination, targetWidth, targetHeight, destinationStride, options, out error);

            case ResizeMode.Fill:
                return FillBox(image, destination, targetWidth, targetHeight, destinationStride, options, out error);

            default:
                error = ProcessingError.UnsupportedFeature;
                return false;
        }
    }

    private static bool FitIntoBox(
        in ImageView image,
        Span<byte> destination,
        int targetWidth,
        int targetHeight,
        int destinationStride,
        in ResizeOptions options,
        out ProcessingError error)
    {
        // 目标容量先校验：后面的清零与中央区域写入都直接 Slice，容量不足会抛。
        // TP09/P0-G11：清零宽度与中央偏移必须按目标布局 bpp（布局与源相同），
        // 旧代码固定 *4 使 Rgb24/Gray8 目标被误拒或内容错位。
        var bpp = PixelFormatInfo.Describe(image.Format).BytesPerPixel;
        if (!EnsureDestination(destination, targetWidth, targetHeight, destinationStride, bpp, out error)) return false;

        var (source, sourceWidth, sourceHeight, sourceStride) = image;
        var scale = Math.Min((double)targetWidth / sourceWidth, (double)targetHeight / sourceHeight);
        var fitWidth = Math.Max(1, (int)Math.Round(sourceWidth * scale));
        var fitHeight = Math.Max(1, (int)Math.Round(sourceHeight * scale));
        if (fitWidth == targetWidth && fitHeight == targetHeight)
        {
            return Resize(image, destination, targetWidth, targetHeight, destinationStride, options, out error);
        }

        // T-O08：先按 Pad 背景（Default 全 0）填满目标，再把缩放直接写入中央区域，
        // 省 fitWidth×fitHeight 整幅临时缓冲。居中偏移与 Pad 一致：(target - fit) / 2。
        for (var row = 0; row < targetHeight; row++)
        {
            destination.Slice(row * destinationStride, targetWidth * bpp).Clear();
        }

        var offsetX = (targetWidth - fitWidth) / 2;
        var offsetY = (targetHeight - fitHeight) / 2;
        var slice = destination.Slice(offsetY * destinationStride + offsetX * bpp);
        return Resize(image, slice, fitWidth, fitHeight, destinationStride, options, out error);
    }

    private static bool FillBox(
        in ImageView image,
        Span<byte> destination,
        int targetWidth,
        int targetHeight,
        int destinationStride,
        in ResizeOptions options,
        out ProcessingError error)
    {
        var (source, sourceWidth, sourceHeight, sourceStride) = image;
        // TP14：中间缓冲按源布局 bpp 分配，不能再固定按 RGBA 四字节解释。
        var fillBpp = PixelFormatInfo.Describe(image.Format).BytesPerPixel;
        var scale = Math.Max((double)targetWidth / sourceWidth, (double)targetHeight / sourceHeight);
        var fillWidth = Math.Max(targetWidth, (int)Math.Round(sourceWidth * scale));
        var fillHeight = Math.Max(targetHeight, (int)Math.Round(sourceHeight * scale));
        var length = (long)fillWidth * fillHeight * fillBpp;
        if (length > int.MaxValue)
        {
            error = ProcessingError.DimensionTooLarge;
            return false;
        }

        using var scratch = new PooledBuffer((int)length);
        var temporary = scratch.View;
        if (!Resize(image, temporary, fillWidth, fillHeight, fillWidth * fillBpp, options, out error))
        {
            return false;
        }

        var x = (fillWidth - targetWidth) / 2;
        var y = (fillHeight - targetHeight) / 2;
        return Crop(new ImageView(temporary, fillWidth, fillHeight, fillWidth * fillBpp, image.Format), x, y, targetWidth, targetHeight, destination, destinationStride, out error);
    }
}
