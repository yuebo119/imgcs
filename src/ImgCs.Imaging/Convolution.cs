using ImgCs.Primitives.Memory;
using ImgCs.Primitives.Pixels;

namespace ImgCs.Imaging;

/// <summary>
/// 可分离卷积（ADR-017）：高斯模糊与反锐化掩模共用。
/// 两趟执行（水平到中间缓冲、垂直到位图），核半径 ceil(3σ)，边界按 clamp 扩展，
/// 权重 Q16 定点、像素累加整数（与 Resampler 同法），alpha 按通道独立处理。
/// </summary>
internal static class Convolution
{
    /// <summary>核半径上限：σ ≤ 50 时半径 ≤ 150，核长 ≤ 301。</summary>
    private const int MaxRadius = 150;

    /// <summary>构建归一化 Q16 高斯核，返回半径与权重数组（长度 2*radius+1）。</summary>
    public static bool TryBuildKernel(double sigma, out int radius, out int[] weights)
    {
        radius = 0;
        weights = [];
        if (double.IsNaN(sigma) || sigma < 0.1 || sigma > 50.0)
        {
            return false;
        }

        radius = Math.Min(MaxRadius, (int)Math.Ceiling(3.0 * sigma));
        var length = radius * 2 + 1;
        var raw = new double[length];
        var twoSigmaSquared = 2.0 * sigma * sigma;
        double sum = 0;
        for (var i = 0; i < length; i++)
        {
            var distance = i - radius;
            var weight = Math.Exp(-(distance * distance) / twoSigmaSquared);
            raw[i] = weight;
            sum += weight;
        }

        weights = new int[length];
        var accumulated = 0;
        for (var i = 0; i < length; i++)
        {
            var quantized = (int)Math.Round(raw[i] / sum * 65536);
            accumulated += quantized;
            weights[i] = quantized;
        }

        // 末项补足，保证权重和为 65536（常量图不变的必要条件）。
        weights[length - 1] += 65536 - accumulated;
        return true;
    }

    /// <summary>
    /// 两趟可分离模糊。中间缓冲走池；<paramref name="scratchOut"/> 为 null 表示调用方不需要中间结果。
    /// </summary>
    public static void Blur(
        ReadOnlySpan<byte> source,
        int stride,
        Span<byte> destination,
        int destinationStride,
        int width,
        int height,
        in PixelFormatInfo.Layout layout,
        int radius,
        int[] weights)
    {
        var bpp = layout.BytesPerPixel;
        var intermediateStride = width * bpp;
        var scratch = BufferPool.Rent(intermediateStride * height, out var intermediate);
        try
        {
            BlurHorizontal(source, stride, intermediate, intermediateStride, width, height, bpp, radius, weights);
            BlurVertical(intermediate, intermediateStride, destination, destinationStride, width, height, bpp, radius, weights);
        }
        finally
        {
            BufferPool.Return(scratch);
        }
    }

    /// <summary>
    /// 反锐化掩模：destination = source + amount/100 × (source − blurred)，按 threshold 抑制低反差区域。
    /// 只处理 RGB 通道，alpha 直通复制。
    /// </summary>
    public static void UnsharpMask(
        ReadOnlySpan<byte> source,
        int stride,
        Span<byte> destination,
        int destinationStride,
        int width,
        int height,
        in PixelFormatInfo.Layout layout,
        int radius,
        int[] weights,
        int amountPercent,
        int threshold)
    {
        var bpp = layout.BytesPerPixel;
        var intermediateStride = width * bpp;
        var scratch = BufferPool.Rent(intermediateStride * height, out var blurred);
        try
        {
            BlurHorizontal(source, stride, blurred, intermediateStride, width, height, bpp, radius, weights);
            BlurVertical(blurred, intermediateStride, blurred, intermediateStride, width, height, bpp, radius, weights);

            var r0 = layout.RedOffset;
            var g0 = layout.GreenOffset;
            var b0 = layout.BlueOffset;
            var a0 = layout.AlphaOffset;
            for (var y = 0; y < height; y++)
            {
                var row = source.Slice(y * stride, width * bpp);
                var blurRow = blurred.Slice(y * intermediateStride, width * bpp);
                var target = destination.Slice(y * destinationStride, width * bpp);
                for (var x = 0; x < width; x++)
                {
                    var p = x * bpp;
                    target[p + r0] = Sharpen(row[p + r0], blurRow[p + r0], amountPercent, threshold);
                    target[p + g0] = Sharpen(row[p + g0], blurRow[p + g0], amountPercent, threshold);
                    target[p + b0] = Sharpen(row[p + b0], blurRow[p + b0], amountPercent, threshold);
                    if (a0 >= 0) target[p + a0] = row[p + a0];
                }
            }
        }
        finally
        {
            BufferPool.Return(scratch);
        }
    }

    private static byte Sharpen(byte original, byte blurred, int amountPercent, int threshold)
    {
        var difference = original - blurred;
        if (Math.Abs(difference) < threshold)
        {
            return original;
        }

        var value = original + difference * amountPercent / 100;
        return value <= 0 ? (byte)0 : value >= 255 ? (byte)255 : (byte)value;
    }

    private static void BlurHorizontal(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height, int bpp, int radius, int[] weights)
    {
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * bpp);
            var target = destination.Slice(y * destinationStride, width * bpp);
            for (var x = 0; x < width; x++)
            {
                var p = x * bpp;
                for (var c = 0; c < bpp; c++)
                {
                    long accumulator = 0;
                    for (var k = -radius; k <= radius; k++)
                    {
                        var sampleX = Math.Clamp(x + k, 0, width - 1);
                        accumulator += (long)weights[k + radius] * row[sampleX * bpp + c];
                    }

                    target[p + c] = Round(accumulator);
                }
            }
        }
    }

    private static void BlurVertical(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height, int bpp, int radius, int[] weights)
    {
        for (var y = 0; y < height; y++)
        {
            var target = destination.Slice(y * destinationStride, width * bpp);
            for (var x = 0; x < width; x++)
            {
                var p = x * bpp;
                for (var c = 0; c < bpp; c++)
                {
                    long accumulator = 0;
                    for (var k = -radius; k <= radius; k++)
                    {
                        var sampleY = Math.Clamp(y + k, 0, height - 1);
                        accumulator += (long)weights[k + radius] * source[sampleY * sourceStride + p + c];
                    }

                    target[p + c] = Round(accumulator);
                }
            }
        }
    }

    private static byte Round(long value)
    {
        var rounded = (value + 32768) >> 16;
        return rounded <= 0 ? (byte)0 : rounded >= 255 ? (byte)255 : (byte)rounded;
    }
}
