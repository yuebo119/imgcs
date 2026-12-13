using System.Runtime.Intrinsics;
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
    /// 两趟可分离模糊。水平趟写入池租借的中间缓冲，方法结束即归还，调用方只拿到最终结果。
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
        // T-O08：滑动窗口 strip（原实现水平趟写整幅 intermediateStride×height，4000×3000 约 48 MB）。
        var windowSize = 1;
        while (windowSize < radius * 2 + 1) windowSize <<= 1;
        var windowMask = windowSize - 1;
        using var stripOwner = new PooledBuffer(windowSize * intermediateStride);
        var strip = stripOwner.View;
        var generated = 0;
        for (var y = 0; y < height; y++)
        {
            var needEnd = Math.Min(y + radius + 1, height);
            while (generated < needEnd)
            {
                BlurHorizontalRow(source.Slice(generated * stride, width * bpp), strip.Slice((generated & windowMask) * intermediateStride, intermediateStride), width, bpp, radius, weights);
                generated++;
            }

            BlurVerticalRowStrip(strip, intermediateStride, windowMask, width, height, y, bpp, radius, weights, destination.Slice(y * destinationStride, width * bpp));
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
        // T-O08：滑动窗口 strip + 垂直趟结果直写目标行后融合 Sharpen，
        // 省掉 blurred 与 blurredVertical 两块整幅缓冲（原各 intermediateStride×height）。
        // 垂直趟只读 strip（水平模糊值），不再就地读写，P0-C06 的污染前提消失。
        var windowSize = 1;
        while (windowSize < radius * 2 + 1) windowSize <<= 1;
        var windowMask = windowSize - 1;
        using var stripOwner = new PooledBuffer(windowSize * intermediateStride);
        var strip = stripOwner.View;

        var r0 = layout.RedOffset;
        var g0 = layout.GreenOffset;
        var b0 = layout.BlueOffset;
        var a0 = layout.AlphaOffset;
        var generated = 0;
        for (var y = 0; y < height; y++)
        {
            var needEnd = Math.Min(y + radius + 1, height);
            while (generated < needEnd)
            {
                BlurHorizontalRow(source.Slice(generated * stride, width * bpp), strip.Slice((generated & windowMask) * intermediateStride, intermediateStride), width, bpp, radius, weights);
                generated++;
            }

            var row = source.Slice(y * stride, width * bpp);
            var target = destination.Slice(y * destinationStride, width * bpp);
            BlurVerticalRowStrip(strip, intermediateStride, windowMask, width, height, y, bpp, radius, weights, target);
            if (bpp == 1)
            {
                // TP09：灰度单通道特化——Sharpen 只调一次，避免同值重复计算。
                for (var x = 0; x < width; x++)
                {
                    target[x] = Sharpen(row[x], target[x], amountPercent, threshold);
                }

                continue;
            }

            for (var x = 0; x < width; x++)
            {
                var p = x * bpp;
                target[p + r0] = Sharpen(row[p + r0], target[p + r0], amountPercent, threshold);
                target[p + g0] = Sharpen(row[p + g0], target[p + g0], amountPercent, threshold);
                target[p + b0] = Sharpen(row[p + b0], target[p + b0], amountPercent, threshold);
                if (a0 >= 0) target[p + a0] = row[p + a0];
            }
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

    private static void BlurHorizontalRow(ReadOnlySpan<byte> row, Span<byte> target, int width, int bpp, int radius, int[] weights)
    {
        var taps = radius * 2 + 1;
        // 内区（两侧都有完整邻域）不需要 clamp，单独走无分支路径。
        var interiorStart = Math.Min(radius, width);
        var interiorEnd = Math.Max(interiorStart, width - radius);

        for (var x = 0; x < interiorStart; x++)
        {
            BlurPixelHorizontal(row, target, x, width, bpp, radius, taps, weights);
        }

        if (bpp == 4)
        {
            for (var x = interiorStart; x < interiorEnd; x++)
            {
                // 4 通道装进一个 Vector128<int>，逐 tap 乘加；两个累加器打断依赖链。
                var acc0 = Vector128<int>.Zero;
                var acc1 = Vector128<int>.Zero;
                var p = (x - radius) * 4;
                for (var k = 0; k < taps; k += 2, p += 8)
                {
                    acc0 += Vector128.Create((int)row[p], (int)row[p + 1], (int)row[p + 2], (int)row[p + 3])
                            * Vector128.Create(weights[k]);
                    if (k + 1 < taps)
                    {
                        acc1 += Vector128.Create((int)row[p + 4], (int)row[p + 5], (int)row[p + 6], (int)row[p + 7])
                                * Vector128.Create(weights[k + 1]);
                    }
                }

                var total = acc0 + acc1;
                target[x * 4] = Round(total.GetElement(0));
                target[x * 4 + 1] = Round(total.GetElement(1));
                target[x * 4 + 2] = Round(total.GetElement(2));
                target[x * 4 + 3] = Round(total.GetElement(3));
            }
        }
        else
        {
            for (var x = interiorStart; x < interiorEnd; x++)
            {
                BlurPixelHorizontal(row, target, x, width, bpp, radius, taps, weights);
            }
        }

        for (var x = interiorEnd; x < width; x++)
        {
            BlurPixelHorizontal(row, target, x, width, bpp, radius, taps, weights);
        }
    }

    /// <summary>边界与非常规布局的通用像素：逐通道标量累加，索引按 clamp 取。</summary>
    private static void BlurPixelHorizontal(ReadOnlySpan<byte> row, Span<byte> target, int x, int width, int bpp, int radius, int taps, int[] weights)
    {
        var p = x * bpp;
        for (var c = 0; c < bpp; c++)
        {
            long accumulator = 0;
            for (var k = 0; k < taps; k++)
            {
                var sampleX = x + k - radius;
                if (sampleX < 0) sampleX = 0;
                else if (sampleX >= width) sampleX = width - 1;
                accumulator += (long)weights[k] * row[sampleX * bpp + c];
            }

            target[p + c] = Round(accumulator);
        }
    }

    private static void BlurVerticalRowStrip(ReadOnlySpan<byte> strip, int stripStride, int windowMask, int width, int height, int y, int bpp, int radius, int[] weights, Span<byte> target)
    {
        var taps = radius * 2 + 1;
        // 垂直方向同样先判断是否有完整邻域；无分支路径按整行处理。行号经 2 的幂掩码映射到 strip 槽。
        var interior = y >= radius && y < height - radius;
        if (interior && bpp == 4)
        {
            for (var x = 0; x < width; x++)
            {
                var acc0 = Vector128<int>.Zero;
                var acc1 = Vector128<int>.Zero;
                var col = x * 4;
                for (var k = 0; k < taps; k += 2)
                {
                    var p0 = ((y - radius + k) & windowMask) * stripStride + col;
                    acc0 += Vector128.Create((int)strip[p0], (int)strip[p0 + 1], (int)strip[p0 + 2], (int)strip[p0 + 3])
                            * Vector128.Create(weights[k]);
                    if (k + 1 < taps)
                    {
                        var p1 = ((y - radius + k + 1) & windowMask) * stripStride + col;
                        acc1 += Vector128.Create((int)strip[p1], (int)strip[p1 + 1], (int)strip[p1 + 2], (int)strip[p1 + 3])
                                * Vector128.Create(weights[k + 1]);
                    }
                }

                var total = acc0 + acc1;
                target[x * 4] = Round(total.GetElement(0));
                target[x * 4 + 1] = Round(total.GetElement(1));
                target[x * 4 + 2] = Round(total.GetElement(2));
                target[x * 4 + 3] = Round(total.GetElement(3));
            }

            return;
        }

        for (var x = 0; x < width; x++)
        {
            var p = x * bpp;
            for (var c = 0; c < bpp; c++)
            {
                long accumulator = 0;
                for (var k = 0; k < taps; k++)
                {
                    var sampleY = y + k - radius;
                    if (sampleY < 0) sampleY = 0;
                    else if (sampleY >= height) sampleY = height - 1;
                    accumulator += (long)weights[k] * strip[(sampleY & windowMask) * stripStride + p + c];
                }

                target[p + c] = Round(accumulator);
            }
        }
    }

    private static byte Round(long value)
    {
        var rounded = (value + 32768) >> 16;
        return rounded <= 0 ? (byte)0 : rounded >= 255 ? (byte)255 : (byte)rounded;
    }
}
