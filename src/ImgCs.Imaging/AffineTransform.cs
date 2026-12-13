namespace ImgCs.Imaging;

/// <summary>
/// 仿射变换：输出画布为变换后外接框，逆矩阵映射采样，框外透明。
/// 采样支持 Nearest 与 Bilinear，权重 Q16 定点、像素累加整数。
/// </summary>
internal static class AffineTransform
{
    private const double Epsilon = 1e-9;

    public static bool TryGetSize(
        int sourceWidth,
        int sourceHeight,
        double m11,
        double m12,
        double m21,
        double m22,
        double offsetX,
        double offsetY,
        out int destinationWidth,
        out int destinationHeight,
        out ProcessingError error)
    {
        destinationWidth = 0;
        destinationHeight = 0;
        if (!ComputeBounds(sourceWidth, sourceHeight, m11, m12, m21, m22, offsetX, offsetY,
                out _, out _, out _, out var width, out var height, out error))
        {
            return false;
        }

        // TP09：输出尺寸门禁与全库尺寸上限同口径（与 Rotator 同批）。
        if (width > ImageSizeLimits.MaxEdge || height > ImageSizeLimits.MaxEdge ||
            (long)width * height > ImageSizeLimits.MaxPixels)
        {
            error = ProcessingError.DimensionTooLarge;
            return false;
        }

        destinationWidth = width;
        destinationHeight = height;
        return true;
    }

    public static bool TryAffine(
        ReadOnlySpan<byte> source,
        int sourceWidth,
        int sourceHeight,
        int sourceStride,
        Span<byte> destination,
        int destinationStride,
        double m11,
        double m12,
        double m21,
        double m22,
        double offsetX,
        double offsetY,
        ResamplerKind kind,
        out int destinationWidth,
        out int destinationHeight,
        out ProcessingError error)
    {
        if (!ComputeBounds(sourceWidth, sourceHeight, m11, m12, m21, m22, offsetX, offsetY,
                out var minX, out var minY, out var determinant, out var width, out var height, out error))
        {
            destinationWidth = 0;
            destinationHeight = 0;
            return false;
        }

        destinationWidth = width;
        destinationHeight = height;

        if (kind is not (ResamplerKind.Nearest or ResamplerKind.Bilinear))
        {
            error = ProcessingError.UnsupportedFeature;
            return false;
        }

        var required = (long)destinationStride * (height - 1) + (long)width * 4;
        if (destinationStride < width * 4 || destination.Length < required)
        {
            error = ProcessingError.DestinationTooSmall;
            return false;
        }

        var baseX = offsetX - minX;
        var baseY = offsetY - minY;
        for (var y = 0; y < height; y++)
        {
            var row = destination.Slice(y * destinationStride, width * 4);
            row.Clear();
            var dy = y - baseY;
            for (var x = 0; x < width; x++)
            {
                var dx = x - baseX;
                var sourceX = (m22 * dx - m12 * dy) / determinant;
                var sourceY = (-m21 * dx + m11 * dy) / determinant;
                if (sourceX < -Epsilon || sourceY < -Epsilon || sourceX > sourceWidth - 1 + Epsilon || sourceY > sourceHeight - 1 + Epsilon) continue;
                sourceX = Math.Clamp(sourceX, 0, sourceWidth - 1);
                sourceY = Math.Clamp(sourceY, 0, sourceHeight - 1);

                var target = row.Slice(x * 4, 4);
                if (kind == ResamplerKind.Nearest)
                {
                    var nearestX = Math.Clamp((int)Math.Round(sourceX, MidpointRounding.AwayFromZero), 0, sourceWidth - 1);
                    var nearestY = Math.Clamp((int)Math.Round(sourceY, MidpointRounding.AwayFromZero), 0, sourceHeight - 1);
                    source.Slice(nearestY * sourceStride + nearestX * 4, 4).CopyTo(target);
                    continue;
                }

                var x0 = Math.Clamp((int)Math.Floor(sourceX), 0, sourceWidth - 1);
                var y0 = Math.Clamp((int)Math.Floor(sourceY), 0, sourceHeight - 1);
                var x1 = Math.Min(x0 + 1, sourceWidth - 1);
                var y1 = Math.Min(y0 + 1, sourceHeight - 1);
                var fx = Math.Clamp(sourceX - x0, 0, 1);
                var fy = Math.Clamp(sourceY - y0, 0, 1);
                var w00 = (int)Math.Round((1 - fx) * (1 - fy) * 65536);
                var w10 = (int)Math.Round(fx * (1 - fy) * 65536);
                var w01 = (int)Math.Round((1 - fx) * fy * 65536);
                var w11 = 65536 - w00 - w10 - w01;
                var p00 = y0 * sourceStride + x0 * 4;
                var p10 = y0 * sourceStride + x1 * 4;
                var p01 = y1 * sourceStride + x0 * 4;
                var p11 = y1 * sourceStride + x1 * 4;
                for (var c = 0; c < 4; c++)
                {
                    var value = (long)w00 * source[p00 + c] + (long)w10 * source[p10 + c]
                        + (long)w01 * source[p01 + c] + (long)w11 * source[p11 + c];
                    target[c] = Clamp(value);
                }
            }
        }

        error = ProcessingError.None;
        return true;
    }

    private static bool ComputeBounds(
        int sourceWidth,
        int sourceHeight,
        double m11,
        double m12,
        double m21,
        double m22,
        double offsetX,
        double offsetY,
        out double minX,
        out double minY,
        out double determinant,
        out int destinationWidth,
        out int destinationHeight,
        out ProcessingError error)
    {
        minX = 0;
        minY = 0;
        determinant = 0;
        destinationWidth = 0;
        destinationHeight = 0;
        if (sourceWidth <= 0 || sourceHeight <= 0 ||
            !double.IsFinite(m11) || !double.IsFinite(m12) || !double.IsFinite(m21) || !double.IsFinite(m22) ||
            !double.IsFinite(offsetX) || !double.IsFinite(offsetY))
        {
            error = ProcessingError.InvalidArgument;
            return false;
        }

        determinant = m11 * m22 - m12 * m21;
        if (Math.Abs(determinant) < 1e-12)
        {
            error = ProcessingError.InvalidArgument;
            return false;
        }

        double maxX = double.MinValue, maxY = double.MinValue;
        minX = double.MaxValue;
        minY = double.MaxValue;
        ReadOnlySpan<int> xs = [0, sourceWidth - 1, 0, sourceWidth - 1];
        ReadOnlySpan<int> ys = [0, 0, sourceHeight - 1, sourceHeight - 1];
        for (var i = 0; i < 4; i++)
        {
            var x = m11 * xs[i] + m12 * ys[i] + offsetX;
            var y = m21 * xs[i] + m22 * ys[i] + offsetY;
            minX = Math.Min(minX, x);
            maxX = Math.Max(maxX, x);
            minY = Math.Min(minY, y);
            maxY = Math.Max(maxY, y);
        }

        var width = (int)Math.Floor(maxX - minX + Epsilon) + 1;
        var height = (int)Math.Floor(maxY - minY + Epsilon) + 1;
        if (width <= 0 || height <= 0 || (long)width * height > ImageSizeLimits.MaxPixels)
        {
            error = ProcessingError.DimensionTooLarge;
            return false;
        }

        destinationWidth = width;
        destinationHeight = height;
        error = ProcessingError.None;
        return true;
    }

    private static byte Clamp(long value)
    {
        var rounded = (value + 32768) >> 16;
        return rounded <= 0 ? (byte)0 : rounded >= 255 ? (byte)255 : (byte)rounded;
    }
}
