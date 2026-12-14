namespace ImgCs.Imaging;

/// <summary>
/// 任意角度旋转：输出画布为源矩形旋转后的外接框，逆映射采样，框外填充透明。
/// 采样支持 Nearest 与 Bilinear，权重 Q16 定点、像素累加整数（与 Resampler 同法）。
/// </summary>
internal static class Rotator
{
    private const double DegreesToRadians = Math.PI / 180.0;

    public static bool TryGetSize(int sourceWidth, int sourceHeight, double angleDegrees, out int destinationWidth, out int destinationHeight, out ProcessingError error)
    {
        destinationWidth = 0;
        destinationHeight = 0;
        if (sourceWidth <= 0 || sourceHeight <= 0 || double.IsNaN(angleDegrees) || angleDegrees is < -360 or > 360)
        {
            error = ProcessingError.InvalidArgument;
            return false;
        }

        var (width, height) = ComputeSize(sourceWidth, sourceHeight, angleDegrees);
        // TP09：输出尺寸门禁与全库尺寸上限同口径（外接框可达 ~2 倍像素）。
        if (width > ImageSizeLimits.MaxEdge || height > ImageSizeLimits.MaxEdge ||
            (long)width * height > ImageSizeLimits.MaxPixels)
        {
            error = ProcessingError.DimensionTooLarge;
            return false;
        }

        destinationWidth = width;
        destinationHeight = height;
        error = ProcessingError.None;
        return true;
    }

    public static bool TryRotate(
        ReadOnlySpan<byte> source,
        int sourceWidth,
        int sourceHeight,
        int sourceStride,
        Span<byte> destination,
        int destinationStride,
        double angleDegrees,
        ResamplerKind kind,
        out int destinationWidth,
        out int destinationHeight,
        out ProcessingError error)
    {
        if (!TryGetSize(sourceWidth, sourceHeight, angleDegrees, out var width, out var height, out error))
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

        var radians = angleDegrees * DegreesToRadians;
        var cos = Math.Cos(radians);
        var sin = Math.Sin(radians);
        var halfSourceWidth = (sourceWidth - 1) / 2.0;
        var halfSourceHeight = (sourceHeight - 1) / 2.0;
        var halfDestinationWidth = (width - 1) / 2.0;
        var halfDestinationHeight = (height - 1) / 2.0;

        for (var y = 0; y < height; y++)
        {
            var row = destination.Slice(y * destinationStride, width * 4);
            row.Clear();
            var dy = y - halfDestinationHeight;
            for (var x = 0; x < width; x++)
            {
                var dx = x - halfDestinationWidth;
                var sourceX = cos * dx + sin * dy + halfSourceWidth;
                var sourceY = -sin * dx + cos * dy + halfSourceHeight;
                // 三角函数残差可把整数边界推到 ±1e-16，容差后再夹回有效区间。
                if (sourceX < -1e-9 || sourceY < -1e-9 || sourceX > sourceWidth - 1 + 1e-9 || sourceY > sourceHeight - 1 + 1e-9) continue;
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

    private static (int Width, int Height) ComputeSize(int sourceWidth, int sourceHeight, double angleDegrees)
    {
        var radians = angleDegrees * DegreesToRadians;
        var cos = Math.Cos(radians);
        var sin = Math.Sin(radians);
        var halfWidth = (sourceWidth - 1) / 2.0;
        var halfHeight = (sourceHeight - 1) / 2.0;
        double minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, maxY = double.MinValue;
        ReadOnlySpan<double> xs = [-halfWidth, halfWidth, -halfWidth, halfWidth];
        ReadOnlySpan<double> ys = [-halfHeight, -halfHeight, halfHeight, halfHeight];
        for (var i = 0; i < 4; i++)
        {
            var rx = xs[i] * cos - ys[i] * sin;
            var ry = xs[i] * sin + ys[i] * cos;
            minX = Math.Min(minX, rx);
            maxX = Math.Max(maxX, rx);
            minY = Math.Min(minY, ry);
            maxY = Math.Max(maxY, ry);
        }

        // 审计修复（2026-12-14）：外接框尺寸超 int 时曾直接 (int) 转换（实现依赖，通常 MinValue）
        // 再被 Max(1, ...) 钳成 1，超大源被误判为 1×1 合法。超 int 饱和为 int.MaxValue，
        // 由 TryGetSize 的尺寸门禁统一拒绝。
        var widthD = Math.Floor(maxX - minX + 1e-9) + 1;
        var heightD = Math.Floor(maxY - minY + 1e-9) + 1;
        var width = widthD >= int.MaxValue ? int.MaxValue : (int)widthD;
        var height = heightD >= int.MaxValue ? int.MaxValue : (int)heightD;
        return (Math.Max(1, width), Math.Max(1, height));
    }

    private static byte Clamp(long value)
    {
        var rounded = (value + 32768) >> 16;
        return rounded <= 0 ? (byte)0 : rounded >= 255 ? (byte)255 : (byte)rounded;
    }
}
