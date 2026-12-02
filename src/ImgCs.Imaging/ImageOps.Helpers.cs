using ImgCs.Primitives.Pixels;

namespace ImgCs.Imaging;

/// <summary>图像处理门面的共享校验：布局解析、源与目标容量、过滤参数范围。</summary>
public static partial class ImageOps
{
    /// <summary>滤镜的双侧校验：先解析布局，再按布局 bpp 校验源与目标。</summary>
    private static bool EnsureFilterBuffers(
        ReadOnlySpan<byte> source,
        int width,
        int height,
        int sourceStride,
        Span<byte> destination,
        int destinationStride,
        PixelFormat format,
        out PixelFormatInfo.Layout layout,
        out ProcessingError error)
    {
        layout = PixelFormatInfo.Describe(format);
        if (!layout.IsValid)
        {
            error = ProcessingError.InvalidArgument;
            return false;
        }

        if (!Ensure(source, width, height, sourceStride, layout.BytesPerPixel, out error)) return false;
        return Ensure(destination, width, height, destinationStride, layout.BytesPerPixel, out error);
    }

    private static bool IsPercentValid(int percent) => percent is >= -100 and <= 100;

    private static bool Ensure(ReadOnlySpan<byte> pixels, int width, int height, int stride, out ProcessingError error)
        => Ensure(pixels, width, height, stride, 4, out error);

    private static bool Ensure(ReadOnlySpan<byte> pixels, int width, int height, int stride, int bytesPerPixel, out ProcessingError error)
    {
        if (width <= 0 || height <= 0 || stride < width * bytesPerPixel)
        {
            error = ProcessingError.InvalidArgument;
            return false;
        }

        if ((long)width * height > ImageSizeLimits.MaxPixels)
        {
            error = ProcessingError.DimensionTooLarge;
            return false;
        }

        var required = (long)stride * (height - 1) + (long)width * bytesPerPixel;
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
