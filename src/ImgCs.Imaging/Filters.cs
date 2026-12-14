using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using ImgCs.Primitives.Pixels;

namespace ImgCs.Imaging;

/// <summary>
/// 逐像素滤镜的 RGBA8 快路径（ADR-017）。所有函数不改动 alpha（除非滤镜语义就是改 alpha，如 Opacity），
/// RGB 按整数运算后钳位；调用方保证 stride、尺寸与布局已校验（由 <see cref="ImageOps"/> 负责）。
///
/// 每个滤镜有两套实现：本文件的 <c>XxxRgba32</c> 为硬编码 4 通道快路径（偏移与 bpp 都是编译期常量，
/// 无逐像素分支），<c>Filters.Layout.cs</c> 的 <c>Xxx</c> 为通用路径（按布局偏移取值，含 alpha 存在性分支）。
/// 分派在 <see cref="ImageOps"/> 入口做一次。实测通用路径让 RGBA8 慢 15% 以上，
/// 故默认布局保留专用快路径（ADR-017 风险应对条款）。共享数值辅助见 <c>Filters.Helpers.cs</c>。
/// </summary>
internal static partial class Filters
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

        // P3-3（2026-12-14）：4 像素一批向量化。亮度 /1000 与混合 /100 都是整数除法，
        // SIMD 无除法指令，用「上取整魔数乘移位 + 越界回退一位」精确复现：
        //   8389/2^23 > 1/1000、5243/2^19 > 1/100，误差上界 < 0.012，故商最多偏大 1，
        //   用 q*除数 > 被除数 时 q-1 修正；C# 整除向零取整，负数先取绝对值再回填符号。
        var factorV = Vector128.Create(factor);
        var mask8 = Vector128.Create(0xFF);
        var v299 = Vector128.Create(299);
        var v587 = Vector128.Create(587);
        var v114 = Vector128.Create(114);
        var v500 = Vector128.Create(500);
        var v8389 = Vector128.Create(8389);
        var v5243 = Vector128.Create(5243);
        var v1000 = Vector128.Create(1000);
        var v100 = Vector128.Create(100);
        var v255 = Vector128.Create(255);
        var one = Vector128.Create(1);
        var zero = Vector128<int>.Zero;

        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * 4);
            var target = destination.Slice(y * destinationStride, width * 4);
            ref var srcRef = ref MemoryMarshal.GetReference(row);
            ref var dstRef = ref MemoryMarshal.GetReference(target);

            var x = 0;
            if (Vector128.IsHardwareAccelerated)
            {
                for (; x + 4 <= width; x += 4)
                {
                    var packed = Vector128.LoadUnsafe(ref srcRef, (nuint)(x * 4)).AsInt32();
                    var r = Vector128.BitwiseAnd(packed, mask8);
                    var g = Vector128.BitwiseAnd(Vector128.ShiftRightLogical(packed, 8), mask8);
                    var b = Vector128.BitwiseAnd(Vector128.ShiftRightLogical(packed, 16), mask8);
                    var a = Vector128.ShiftRightLogical(packed, 24);

                    var sum = Vector128.Add(
                        Vector128.Add(Vector128.Multiply(r, v299), Vector128.Multiply(g, v587)),
                        Vector128.Add(Vector128.Multiply(b, v114), v500));
                    var gray = DivFloor1000(sum, v8389, v1000, one);

                    var outR = ClampChannel(Vector128.Add(gray, DivTrunc100(Vector128.Multiply(Vector128.Subtract(r, gray), factorV), v5243, v100, one)), v255, zero);
                    var outG = ClampChannel(Vector128.Add(gray, DivTrunc100(Vector128.Multiply(Vector128.Subtract(g, gray), factorV), v5243, v100, one)), v255, zero);
                    var outB = ClampChannel(Vector128.Add(gray, DivTrunc100(Vector128.Multiply(Vector128.Subtract(b, gray), factorV), v5243, v100, one)), v255, zero);

                    var result = Vector128.BitwiseOr(
                        a << 24,
                        Vector128.BitwiseOr(
                            outB << 16,
                            Vector128.BitwiseOr(outG << 8, outR)));
                    result.AsByte().StoreUnsafe(ref dstRef, (nuint)(x * 4));
                }
            }

            for (; x < width; x++)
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

    /// <summary>非负有符号整除常量 1000（向下取整）：魔数乘移位后越界回退一位。</summary>
    private static Vector128<int> DivFloor1000(Vector128<int> value, Vector128<int> magic, Vector128<int> divisor, Vector128<int> one)
    {
        var q = Vector128.ShiftRightLogical(Vector128.Multiply(value, magic), 23);
        return Vector128.Subtract(
            q,
            Vector128.BitwiseAnd(Vector128.GreaterThan(Vector128.Multiply(q, divisor), value), one));
    }

    /// <summary>有符号整除常量 100（向零截断）：绝对值乘魔数移位后越界回退一位，再回填符号。</summary>
    private static Vector128<int> DivTrunc100(Vector128<int> value, Vector128<int> magic, Vector128<int> divisor, Vector128<int> one)
    {
        var sign = Vector128.ShiftRightArithmetic(value, 31);
        var abs = Vector128.Abs(value);
        var q = Vector128.ShiftRightLogical(Vector128.Multiply(abs, magic), 19);
        q = Vector128.Subtract(
            q,
            Vector128.BitwiseAnd(Vector128.GreaterThan(Vector128.Multiply(q, divisor), abs), one));
        return Vector128.Subtract(Vector128.Xor(q, sign), sign);
    }

    private static Vector128<int> ClampChannel(Vector128<int> value, Vector128<int> max, Vector128<int> zero) =>
        Vector128.Min(Vector128.Max(value, zero), max);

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
        // P3-3（2026-12-14）：RGB 三通道原样搬运，改为整行 memcpy 后只算 alpha。
        // 旧实现逐像素四写，RGB 部分等于用循环做 memcpy；alpha 计算本身很小。
        var rowBytes = width * 4;
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, rowBytes);
            var target = destination.Slice(y * destinationStride, rowBytes);
            row.CopyTo(target);
            for (var p = 3; p < rowBytes; p += 4)
            {
                target[p] = (byte)(target[p] * percent / 100);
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
}
