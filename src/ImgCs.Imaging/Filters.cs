using ImgCs.Primitives.Pixels;

namespace ImgCs.Imaging;

/// <summary>
/// 逐像素 RGBA8 与多布局滤镜（ADR-017）。所有函数不改动 alpha（除非滤镜语义就是改 alpha，如 Opacity），
/// RGB 按整数运算后钳位；调用方保证 stride、尺寸与布局已校验（由 <see cref="ImageOps"/> 负责）。
///
/// 每个滤镜有两套实现：<c>XxxRgba32</c> 为硬编码 4 通道快路径（偏移与 bpp 都是编译期常量，
/// 无逐像素分支），<c>XxxLayout</c> 为通用路径（按布局偏移取值，含 alpha 存在性分支）。
/// 分派在 <see cref="ImageOps"/> 入口做一次。实测通用路径让 RGBA8 慢 15% 以上，
/// 故默认布局保留专用快路径（ADR-017 风险应对条款）。
/// </summary>
internal static class Filters
{
    // ===== RGBA8 快路径：偏移与 bpp 均为编译期常量 =====

    public static void GrayscaleRgba32(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height)
    {
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * 4);
            var target = destination.Slice(y * destinationStride, width * 4);
            for (var x = 0; x < width; x++)
            {
                var p = x * 4;
                var luma = Luma(row[p], row[p + 1], row[p + 2]);
                target[p] = luma;
                target[p + 1] = luma;
                target[p + 2] = luma;
                target[p + 3] = row[p + 3];
            }
        }
    }

    public static void InvertRgba32(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height)
    {
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * 4);
            var target = destination.Slice(y * destinationStride, width * 4);
            for (var x = 0; x < width; x++)
            {
                var p = x * 4;
                target[p] = (byte)(255 - row[p]);
                target[p + 1] = (byte)(255 - row[p + 1]);
                target[p + 2] = (byte)(255 - row[p + 2]);
                target[p + 3] = row[p + 3];
            }
        }
    }

    public static void BrightnessRgba32(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height, int percent)
    {
        var offset = percent * 255 / 100;
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * 4);
            var target = destination.Slice(y * destinationStride, width * 4);
            for (var x = 0; x < width; x++)
            {
                var p = x * 4;
                target[p] = Clamp(row[p] + offset);
                target[p + 1] = Clamp(row[p + 1] + offset);
                target[p + 2] = Clamp(row[p + 2] + offset);
                target[p + 3] = row[p + 3];
            }
        }
    }

    public static void ContrastRgba32(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height, int percent)
    {
        var factor = 100 + percent;
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * 4);
            var target = destination.Slice(y * destinationStride, width * 4);
            for (var x = 0; x < width; x++)
            {
                var p = x * 4;
                target[p] = Clamp(128 + (row[p] - 128) * factor / 100);
                target[p + 1] = Clamp(128 + (row[p + 1] - 128) * factor / 100);
                target[p + 2] = Clamp(128 + (row[p + 2] - 128) * factor / 100);
                target[p + 3] = row[p + 3];
            }
        }
    }

    public static void SaturationRgba32(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height, int percent)
    {
        var factor = 100 + percent;
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * 4);
            var target = destination.Slice(y * destinationStride, width * 4);
            for (var x = 0; x < width; x++)
            {
                var p = x * 4;
                var gray = Luma(row[p], row[p + 1], row[p + 2]);
                target[p] = Clamp(gray + (row[p] - gray) * factor / 100);
                target[p + 1] = Clamp(gray + (row[p + 1] - gray) * factor / 100);
                target[p + 2] = Clamp(gray + (row[p + 2] - gray) * factor / 100);
                target[p + 3] = row[p + 3];
            }
        }
    }

    public static void GammaRgba32(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height, double gamma)
    {
        Span<byte> lut = stackalloc byte[256];
        var inverse = 1.0 / gamma;
        for (var value = 0; value < 256; value++)
        {
            lut[value] = Clamp((int)Math.Round(255.0 * Math.Pow(value / 255.0, inverse)));
        }

        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * 4);
            var target = destination.Slice(y * destinationStride, width * 4);
            for (var x = 0; x < width; x++)
            {
                var p = x * 4;
                target[p] = lut[row[p]];
                target[p + 1] = lut[row[p + 1]];
                target[p + 2] = lut[row[p + 2]];
                target[p + 3] = row[p + 3];
            }
        }
    }

    public static void SepiaRgba32(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height)
    {
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * 4);
            var target = destination.Slice(y * destinationStride, width * 4);
            for (var x = 0; x < width; x++)
            {
                var p = x * 4;
                int r = row[p], g = row[p + 1], b = row[p + 2];
                target[p] = Clamp((393 * r + 769 * g + 189 * b) >> 10);
                target[p + 1] = Clamp((349 * r + 686 * g + 168 * b) >> 10);
                target[p + 2] = Clamp((272 * r + 534 * g + 131 * b) >> 10);
                target[p + 3] = row[p + 3];
            }
        }
    }

    public static void HueRgba32(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height, double degrees)
    {
        var shift = degrees % 360.0;
        if (shift < 0) shift += 360.0;
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * 4);
            var target = destination.Slice(y * destinationStride, width * 4);
            for (var x = 0; x < width; x++)
            {
                var p = x * 4;
                RgbToHsv(row[p], row[p + 1], row[p + 2], out var hue, out var saturation, out var value);
                if (saturation > 0)
                {
                    hue += shift;
                    if (hue >= 360.0) hue -= 360.0;
                    HsvToRgb(hue, saturation, value, out var r, out var g, out var b);
                    target[p] = r;
                    target[p + 1] = g;
                    target[p + 2] = b;
                }
                else
                {
                    target[p] = row[p];
                    target[p + 1] = row[p + 1];
                    target[p + 2] = row[p + 2];
                }

                target[p + 3] = row[p + 3];
            }
        }
    }

    public static void ColorBalanceRgba32(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height, int redPercent, int greenPercent, int bluePercent)
    {
        var redFactor = 100 + redPercent;
        var greenFactor = 100 + greenPercent;
        var blueFactor = 100 + bluePercent;
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * 4);
            var target = destination.Slice(y * destinationStride, width * 4);
            for (var x = 0; x < width; x++)
            {
                var p = x * 4;
                target[p] = Clamp(row[p] * redFactor / 100);
                target[p + 1] = Clamp(row[p + 1] * greenFactor / 100);
                target[p + 2] = Clamp(row[p + 2] * blueFactor / 100);
                target[p + 3] = row[p + 3];
            }
        }
    }

    public static void ColorizeRgba32(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height, double hue, double saturation)
    {
        var normalizedHue = hue % 360.0;
        if (normalizedHue < 0) normalizedHue += 360.0;
        var normalizedSaturation = Math.Clamp(saturation, 0.0, 1.0);
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * 4);
            var target = destination.Slice(y * destinationStride, width * 4);
            for (var x = 0; x < width; x++)
            {
                var p = x * 4;
                var value = Luma(row[p], row[p + 1], row[p + 2]) / 255.0;
                HsvToRgb(normalizedHue, normalizedSaturation, value, out var r, out var g, out var b);
                target[p] = r;
                target[p + 1] = g;
                target[p + 2] = b;
                target[p + 3] = row[p + 3];
            }
        }
    }

    public static void OpacityRgba32(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height, int percent)
    {
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * 4);
            var target = destination.Slice(y * destinationStride, width * 4);
            for (var x = 0; x < width; x++)
            {
                var p = x * 4;
                target[p] = row[p];
                target[p + 1] = row[p + 1];
                target[p + 2] = row[p + 2];
                target[p + 3] = (byte)(row[p + 3] * percent / 100);
            }
        }
    }

    public static void SigmoidRgba32(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height, double contrast, double midpoint)
    {
        Span<byte> lut = stackalloc byte[256];
        var center = Math.Clamp(midpoint, 0.0, 1.0);
        for (var value = 0; value < 256; value++)
        {
            var x = value / 255.0 - center;
            var y = 1.0 / (1.0 + Math.Exp(-contrast * x));
            lut[value] = Clamp((int)Math.Round(y * 255.0));
        }

        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * 4);
            var target = destination.Slice(y * destinationStride, width * 4);
            for (var x = 0; x < width; x++)
            {
                var p = x * 4;
                target[p] = lut[row[p]];
                target[p + 1] = lut[row[p + 1]];
                target[p + 2] = lut[row[p + 2]];
                target[p + 3] = row[p + 3];
            }
        }
    }

    // ===== 通用布局路径 =====

    public static void Grayscale(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height, in PixelFormatInfo.Layout layout)
    {
        var bpp = layout.BytesPerPixel;
        var r0 = layout.RedOffset;
        var g0 = layout.GreenOffset;
        var b0 = layout.BlueOffset;
        var a0 = layout.AlphaOffset;
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * bpp);
            var target = destination.Slice(y * destinationStride, width * bpp);
            for (var x = 0; x < width; x++)
            {
                var p = x * bpp;
                var luma = Luma(row[p + r0], row[p + g0], row[p + b0]);
                target[p + r0] = luma;
                target[p + g0] = luma;
                target[p + b0] = luma;
                if (a0 >= 0) target[p + a0] = row[p + a0];
            }
        }
    }

    public static void Invert(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height, in PixelFormatInfo.Layout layout)
    {
        var bpp = layout.BytesPerPixel;
        var r0 = layout.RedOffset;
        var g0 = layout.GreenOffset;
        var b0 = layout.BlueOffset;
        var a0 = layout.AlphaOffset;
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * bpp);
            var target = destination.Slice(y * destinationStride, width * bpp);
            for (var x = 0; x < width; x++)
            {
                var p = x * bpp;
                target[p + r0] = (byte)(255 - row[p + r0]);
                target[p + g0] = (byte)(255 - row[p + g0]);
                target[p + b0] = (byte)(255 - row[p + b0]);
                if (a0 >= 0) target[p + a0] = row[p + a0];
            }
        }
    }

    public static void Brightness(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height, int percent, in PixelFormatInfo.Layout layout)
    {
        var bpp = layout.BytesPerPixel;
        var r0 = layout.RedOffset;
        var g0 = layout.GreenOffset;
        var b0 = layout.BlueOffset;
        var a0 = layout.AlphaOffset;
        var offset = percent * 255 / 100;
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * bpp);
            var target = destination.Slice(y * destinationStride, width * bpp);
            for (var x = 0; x < width; x++)
            {
                var p = x * bpp;
                target[p + r0] = Clamp(row[p + r0] + offset);
                target[p + g0] = Clamp(row[p + g0] + offset);
                target[p + b0] = Clamp(row[p + b0] + offset);
                if (a0 >= 0) target[p + a0] = row[p + a0];
            }
        }
    }

    public static void Contrast(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height, int percent, in PixelFormatInfo.Layout layout)
    {
        var bpp = layout.BytesPerPixel;
        var r0 = layout.RedOffset;
        var g0 = layout.GreenOffset;
        var b0 = layout.BlueOffset;
        var a0 = layout.AlphaOffset;
        var factor = 100 + percent;
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * bpp);
            var target = destination.Slice(y * destinationStride, width * bpp);
            for (var x = 0; x < width; x++)
            {
                var p = x * bpp;
                target[p + r0] = Clamp(128 + (row[p + r0] - 128) * factor / 100);
                target[p + g0] = Clamp(128 + (row[p + g0] - 128) * factor / 100);
                target[p + b0] = Clamp(128 + (row[p + b0] - 128) * factor / 100);
                if (a0 >= 0) target[p + a0] = row[p + a0];
            }
        }
    }

    public static void Saturation(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height, int percent, in PixelFormatInfo.Layout layout)
    {
        var bpp = layout.BytesPerPixel;
        var r0 = layout.RedOffset;
        var g0 = layout.GreenOffset;
        var b0 = layout.BlueOffset;
        var a0 = layout.AlphaOffset;
        var factor = 100 + percent;
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * bpp);
            var target = destination.Slice(y * destinationStride, width * bpp);
            for (var x = 0; x < width; x++)
            {
                var p = x * bpp;
                var gray = Luma(row[p + r0], row[p + g0], row[p + b0]);
                target[p + r0] = Clamp(gray + (row[p + r0] - gray) * factor / 100);
                target[p + g0] = Clamp(gray + (row[p + g0] - gray) * factor / 100);
                target[p + b0] = Clamp(gray + (row[p + b0] - gray) * factor / 100);
                if (a0 >= 0) target[p + a0] = row[p + a0];
            }
        }
    }

    public static void Gamma(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height, double gamma, in PixelFormatInfo.Layout layout)
    {
        Span<byte> lut = stackalloc byte[256];
        var inverse = 1.0 / gamma;
        for (var value = 0; value < 256; value++)
        {
            lut[value] = Clamp((int)Math.Round(255.0 * Math.Pow(value / 255.0, inverse)));
        }

        var bpp = layout.BytesPerPixel;
        var r0 = layout.RedOffset;
        var g0 = layout.GreenOffset;
        var b0 = layout.BlueOffset;
        var a0 = layout.AlphaOffset;
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * bpp);
            var target = destination.Slice(y * destinationStride, width * bpp);
            for (var x = 0; x < width; x++)
            {
                var p = x * bpp;
                target[p + r0] = lut[row[p + r0]];
                target[p + g0] = lut[row[p + g0]];
                target[p + b0] = lut[row[p + b0]];
                if (a0 >= 0) target[p + a0] = row[p + a0];
            }
        }
    }

    public static void Sepia(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height, in PixelFormatInfo.Layout layout)
    {
        var bpp = layout.BytesPerPixel;
        var r0 = layout.RedOffset;
        var g0 = layout.GreenOffset;
        var b0 = layout.BlueOffset;
        var a0 = layout.AlphaOffset;
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * bpp);
            var target = destination.Slice(y * destinationStride, width * bpp);
            for (var x = 0; x < width; x++)
            {
                var p = x * bpp;
                int r = row[p + r0], g = row[p + g0], b = row[p + b0];
                target[p + r0] = Clamp((393 * r + 769 * g + 189 * b) >> 10);
                target[p + g0] = Clamp((349 * r + 686 * g + 168 * b) >> 10);
                target[p + b0] = Clamp((272 * r + 534 * g + 131 * b) >> 10);
                if (a0 >= 0) target[p + a0] = row[p + a0];
            }
        }
    }

    /// <summary>色相旋转：RGB→HSV 旋转色相→RGB，饱和度与明度不变。角度归一到 [0,360)。</summary>
    public static void Hue(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height, double degrees, in PixelFormatInfo.Layout layout)
    {
        var bpp = layout.BytesPerPixel;
        var r0 = layout.RedOffset;
        var g0 = layout.GreenOffset;
        var b0 = layout.BlueOffset;
        var a0 = layout.AlphaOffset;
        var shift = degrees % 360.0;
        if (shift < 0) shift += 360.0;
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * bpp);
            var target = destination.Slice(y * destinationStride, width * bpp);
            for (var x = 0; x < width; x++)
            {
                var p = x * bpp;
                RgbToHsv(row[p + r0], row[p + g0], row[p + b0], out var hue, out var saturation, out var value);
                if (saturation > 0)
                {
                    hue += shift;
                    if (hue >= 360.0) hue -= 360.0;
                    HsvToRgb(hue, saturation, value, out var r, out var g, out var b);
                    target[p + r0] = r;
                    target[p + g0] = g;
                    target[p + b0] = b;
                }
                else
                {
                    // 无彩色像素旋转色相无意义，直通（也避免浮点往返引入的舍入误差）。
                    target[p + r0] = row[p + r0];
                    target[p + g0] = row[p + g0];
                    target[p + b0] = row[p + b0];
                }

                if (a0 >= 0) target[p + a0] = row[p + a0];
            }
        }
    }

    /// <summary>三通道增益：每通道按 (100+percent)/100 缩放后钳位。</summary>
    public static void ColorBalance(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height, int redPercent, int greenPercent, int bluePercent, in PixelFormatInfo.Layout layout)
    {
        var bpp = layout.BytesPerPixel;
        var r0 = layout.RedOffset;
        var g0 = layout.GreenOffset;
        var b0 = layout.BlueOffset;
        var a0 = layout.AlphaOffset;
        var redFactor = 100 + redPercent;
        var greenFactor = 100 + greenPercent;
        var blueFactor = 100 + bluePercent;
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * bpp);
            var target = destination.Slice(y * destinationStride, width * bpp);
            for (var x = 0; x < width; x++)
            {
                var p = x * bpp;
                target[p + r0] = Clamp(row[p + r0] * redFactor / 100);
                target[p + g0] = Clamp(row[p + g0] * greenFactor / 100);
                target[p + b0] = Clamp(row[p + b0] * blueFactor / 100);
                if (a0 >= 0) target[p + a0] = row[p + a0];
            }
        }
    }

    /// <summary>着色：先取 BT.601 亮度作明度，再按给定色相与饱和度合成彩色。</summary>
    public static void Colorize(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height, double hue, double saturation, in PixelFormatInfo.Layout layout)
    {
        var bpp = layout.BytesPerPixel;
        var r0 = layout.RedOffset;
        var g0 = layout.GreenOffset;
        var b0 = layout.BlueOffset;
        var a0 = layout.AlphaOffset;
        var normalizedHue = hue % 360.0;
        if (normalizedHue < 0) normalizedHue += 360.0;
        var normalizedSaturation = Math.Clamp(saturation, 0.0, 1.0);
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * bpp);
            var target = destination.Slice(y * destinationStride, width * bpp);
            for (var x = 0; x < width; x++)
            {
                var p = x * bpp;
                var value = Luma(row[p + r0], row[p + g0], row[p + b0]) / 255.0;
                HsvToRgb(normalizedHue, normalizedSaturation, value, out var r, out var g, out var b);
                target[p + r0] = r;
                target[p + g0] = g;
                target[p + b0] = b;
                if (a0 >= 0) target[p + a0] = row[p + a0];
            }
        }
    }

    /// <summary>不透明度：alpha 乘以百分比。无 alpha 存储位的布局由调用方拒绝。</summary>
    public static void Opacity(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height, int percent, in PixelFormatInfo.Layout layout)
    {
        var bpp = layout.BytesPerPixel;
        var a0 = layout.AlphaOffset;
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * bpp);
            var target = destination.Slice(y * destinationStride, width * bpp);
            for (var x = 0; x < width; x++)
            {
                var p = x * bpp;
                for (var c = 0; c < bpp; c++)
                {
                    if (c == a0) continue;
                    target[p + c] = row[p + c];
                }

                target[p + a0] = (byte)(row[p + a0] * percent / 100);
            }
        }
    }

    /// <summary>S 曲线：contrast 控制陡度，midpoint 控制拐点，256 项 LUT。</summary>
    public static void Sigmoid(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height, double contrast, double midpoint, in PixelFormatInfo.Layout layout)
    {
        Span<byte> lut = stackalloc byte[256];
        var center = Math.Clamp(midpoint, 0.0, 1.0);
        for (var value = 0; value < 256; value++)
        {
            var x = value / 255.0 - center;
            var y = 1.0 / (1.0 + Math.Exp(-contrast * x));
            lut[value] = Clamp((int)Math.Round(y * 255.0));
        }

        var bpp = layout.BytesPerPixel;
        var r0 = layout.RedOffset;
        var g0 = layout.GreenOffset;
        var b0 = layout.BlueOffset;
        var a0 = layout.AlphaOffset;
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * bpp);
            var target = destination.Slice(y * destinationStride, width * bpp);
            for (var x = 0; x < width; x++)
            {
                var p = x * bpp;
                target[p + r0] = lut[row[p + r0]];
                target[p + g0] = lut[row[p + g0]];
                target[p + b0] = lut[row[p + b0]];
                if (a0 >= 0) target[p + a0] = row[p + a0];
            }
        }
    }

    /// <summary>BT.601 亮度整数近似：(299R + 587G + 114B + 500) / 1000。</summary>
    private static byte Luma(byte r, byte g, byte b) => (byte)((299 * r + 587 * g + 114 * b + 500) / 1000);

    private static byte Clamp(int value) => value <= 0 ? (byte)0 : value >= 255 ? (byte)255 : (byte)value;

    /// <summary>RGB 到 HSV：hue 单位度 [0,360)，saturation 与 value 为 [0,1]。</summary>
    private static void RgbToHsv(byte r, byte g, byte b, out double hue, out double saturation, out double value)
    {
        var rn = r / 255.0;
        var gn = g / 255.0;
        var bn = b / 255.0;
        var max = Math.Max(rn, Math.Max(gn, bn));
        var min = Math.Min(rn, Math.Min(gn, bn));
        var delta = max - min;
        value = max;
        saturation = max <= 0 ? 0 : delta / max;
        if (delta <= 0)
        {
            hue = 0;
            return;
        }

        if (max == rn) hue = 60.0 * (((gn - bn) / delta) % 6.0);
        else if (max == gn) hue = 60.0 * ((bn - rn) / delta + 2.0);
        else hue = 60.0 * ((rn - gn) / delta + 4.0);
        if (hue < 0) hue += 360.0;
    }

    /// <summary>HSV 到 RGB：hue 单位度，saturation 与 value 为 [0,1]。</summary>
    private static void HsvToRgb(double hue, double saturation, double value, out byte r, out byte g, out byte b)
    {
        var c = value * saturation;
        var h = hue / 60.0;
        var x = c * (1 - Math.Abs(h % 2.0 - 1));
        double rn, gn, bn;
        if (h < 1) (rn, gn, bn) = (c, x, 0);
        else if (h < 2) (rn, gn, bn) = (x, c, 0);
        else if (h < 3) (rn, gn, bn) = (0, c, x);
        else if (h < 4) (rn, gn, bn) = (0, x, c);
        else if (h < 5) (rn, gn, bn) = (x, 0, c);
        else (rn, gn, bn) = (c, 0, x);

        var m = value - c;
        r = Clamp((int)Math.Round((rn + m) * 255.0));
        g = Clamp((int)Math.Round((gn + m) * 255.0));
        b = Clamp((int)Math.Round((bn + m) * 255.0));
    }
}
