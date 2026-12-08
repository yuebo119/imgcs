using ImgCs.Primitives.Pixels;

namespace ImgCs.Imaging;

/// <summary>图像处理门面的共享校验：布局解析、源与目标容量、过滤参数范围。</summary>
public static partial class ImageOps
{
    /// <summary>
    /// 几何入口的布局校验（ADR-023，ADR-035 IR-06 6c 扩展）：几何内核按布局 bpp 处理，
    /// 接受 5 种 8 位布局；16 位布局显式拒绝，不得静默按 8 位解释。
    /// </summary>
    private static bool EnsureGeometry(in ImageView image, out ProcessingError error)
    {
        if (image.Format is not (PixelFormat.Rgba32 or PixelFormat.Bgra32 or PixelFormat.Rgb24 or PixelFormat.Bgr24 or PixelFormat.Gray8))
        {
            error = ProcessingError.UnsupportedFeature;
            return false;
        }

        error = ProcessingError.None;
        return true;
    }

    /// <summary>滤镜的双侧校验：先解析布局，再按布局 bpp 校验源与目标。</summary>
    private static bool EnsureFilterBuffers(
        in ImageView image,
        Span<byte> destination,
        int destinationStride,
        out PixelFormatInfo.Layout layout,
        out ProcessingError error)
    {
        layout = PixelFormatInfo.Describe(image.Format);
        if (!layout.IsValid)
        {
            error = ProcessingError.InvalidArgument;
            return false;
        }

        if (!EnsureSource(image.Pixels, image.Width, image.Height, image.Stride, layout.BytesPerPixel, out error)) return false;
        return EnsureDestination(destination, image.Width, image.Height, destinationStride, layout.BytesPerPixel, out error);
    }

    private static bool IsPercentValid(int percent) => percent is >= -100 and <= 100;

    private static bool EnsureSource(ReadOnlySpan<byte> pixels, int width, int height, int stride, out ProcessingError error)
        => EnsureSource(pixels, width, height, stride, 4, out error);

    /// <summary>
    /// 源缓冲校验（B-6）：尺寸与上限之外，源短于声明尺寸属调用方给的数据不完整，
    /// 返回 InvalidArgument，与编码侧 <c>SourceGuard</c> 一致。只有目标不足才是 DestinationTooSmall。
    /// </summary>
    private static bool EnsureSource(ReadOnlySpan<byte> pixels, int width, int height, int stride, int bytesPerPixel, out ProcessingError error)
    {
        if (!EnsureShape(width, height, stride, bytesPerPixel, out error)) return false;

        var required = (long)stride * (height - 1) + (long)width * bytesPerPixel;
        if (pixels.Length < required)
        {
            error = ProcessingError.InvalidArgument;
            return false;
        }

        error = ProcessingError.None;
        return true;
    }

    private static bool EnsureDestination(ReadOnlySpan<byte> pixels, int width, int height, int stride, out ProcessingError error)
        => EnsureDestination(pixels, width, height, stride, 4, out error);

    private static bool EnsureDestination(ReadOnlySpan<byte> pixels, int width, int height, int stride, int bytesPerPixel, out ProcessingError error)
    {
        if (!EnsureShape(width, height, stride, bytesPerPixel, out error)) return false;

        var required = (long)stride * (height - 1) + (long)width * bytesPerPixel;
        if (pixels.Length < required)
        {
            error = ProcessingError.DestinationTooSmall;
            return false;
        }

        error = ProcessingError.None;
        return true;
    }

    /// <summary>尺寸、步长与全库上限（与解码层同一条，避免「解码被拒、处理通过」的口径分裂）。</summary>
    private static bool EnsureShape(int width, int height, int stride, int bytesPerPixel, out ProcessingError error)
    {
        if (width <= 0 || height <= 0 || stride < width * bytesPerPixel)
        {
            error = ProcessingError.InvalidArgument;
            return false;
        }

        if (width > ImageSizeLimits.MaxEdge || height > ImageSizeLimits.MaxEdge ||
            (long)width * height > ImageSizeLimits.MaxPixels)
        {
            error = ProcessingError.DimensionTooLarge;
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
