using ImgCs.Primitives.Pixels;

namespace ImgCs.Imaging;

/// <summary>任意角度旋转、仿射变换与颜色量化。</summary>
public static partial class ImageOps
{
    /// <summary>计算任意角度旋转后的输出尺寸（源矩形旋转后的外接框）。</summary>
    public static bool GetRotateSize(int sourceWidth, int sourceHeight, in RotateOptions options, out int destinationWidth, out int destinationHeight, out ProcessingError error)
        => Rotator.TryGetSize(sourceWidth, sourceHeight, options.AngleDegrees, out destinationWidth, out destinationHeight, out error);

    /// <summary>任意角度旋转，顺时针为正，框外填充透明；采样支持 Nearest 与 Bilinear。</summary>
    public static bool Rotate(
        in ImageView image,
        Span<byte> destination,
        int destinationStride,
        in RotateOptions options,
        out int destinationWidth,
        out int destinationHeight,
        out ProcessingError error)
    {
        if (!EnsureGeometry(image, out error))
        {
            destinationWidth = 0;
            destinationHeight = 0;
            return false;
        }

        // 任意角度旋转与仿射仍是 4 字节内核（ADR-035 IR-06 6c 只扩展缩放）；非 RGBA/BGRA 显式拒绝。
        if (image.Format is not (PixelFormat.Rgba32 or PixelFormat.Bgra32))
        {
            destinationWidth = 0;
            destinationHeight = 0;
            error = ProcessingError.UnsupportedFeature;
            return false;
        }

        var (source, sourceWidth, sourceHeight, sourceStride) = image;
        if (!EnsureSource(source, sourceWidth, sourceHeight, sourceStride, out error))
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
        in ImageView image,
        Span<byte> destination,
        int destinationStride,
        in AffineOptions options,
        out int destinationWidth,
        out int destinationHeight,
        out ProcessingError error)
    {
        if (!EnsureGeometry(image, out error))
        {
            destinationWidth = 0;
            destinationHeight = 0;
            return false;
        }

        // 仿射仍是 4 字节内核（ADR-035 IR-06 6c 只扩展缩放）；非 RGBA/BGRA 显式拒绝。
        if (image.Format is not (PixelFormat.Rgba32 or PixelFormat.Bgra32))
        {
            destinationWidth = 0;
            destinationHeight = 0;
            error = ProcessingError.UnsupportedFeature;
            return false;
        }

        var (source, sourceWidth, sourceHeight, sourceStride) = image;
        if (!EnsureSource(source, sourceWidth, sourceHeight, sourceStride, out error))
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
        in ImageView image,
        in QuantizeOptions options,
        out QuantizeResult result,
        out ProcessingError error)
    {
        result = default;
        // 量化器按 RGBA 顺序读取三通道，Bgra32 会静默换色，入口显式拒绝（ADR-023）。
        if (image.Format != PixelFormat.Rgba32)
        {
            error = ProcessingError.UnsupportedFeature;
            return false;
        }

        var (source, sourceWidth, sourceHeight, sourceStride) = image;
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
}
