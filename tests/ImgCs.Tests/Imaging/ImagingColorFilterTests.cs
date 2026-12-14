// 色彩变换滤镜测试（ADR-017）：Hue、ColorBalance、Colorize、Opacity、Sigmoid 的恒等条件与方向性。
using ImgCs.Imaging;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Imaging")]
[Trait("Category", "imaging")]
public class ImagingColorFilterTests
{
    [Theory]
    [InlineData(-100)]
    [InlineData(-90)]
    [InlineData(-70)]
    [InlineData(-50)]
    [InlineData(-30)]
    [InlineData(-10)]
    [InlineData(0)]
    [InlineData(10)]
    [InlineData(30)]
    [InlineData(37)]
    [InlineData(50)]
    [InlineData(70)]
    [InlineData(90)]
    [InlineData(100)]
    public void Saturation_VectorizedPath_MatchesScalarOracle(int percent)
    {
        // P3-3 锁定（2026-12-14）：向量路径的 /1000 与有符号 /100 用魔数加校正，
        // 与标量公式必须逐字节一致；宽度 65 覆盖 4 像素批与尾部标量两条路径，
        // 随机 4096 像素覆盖各通道组合。
        const int width = 65, height = 63;
        var source = new byte[width * height * 4];
        var state = 0x1234u;
        for (var i = 0; i < source.Length; i++)
        {
            state = state * 1664525u + 1013904223u;
            source[i] = (byte)(state >> 24);
        }

        var destination = new byte[source.Length];
        Assert.True(ImageOps.Saturation(new ImageView(source, width, height, width * 4, PixelFormat.Rgba32), destination, width * 4, new SaturationOptions { Percent = percent }, out var error), error.ToString());

        var factor = 100 + percent;
        var expected = new byte[source.Length];
        for (var i = 0; i < width * height; i++)
        {
            var p = i * 4;
            var gray = (byte)((299 * source[p] + 587 * source[p + 1] + 114 * source[p + 2] + 500) / 1000);
            expected[p] = Clamp(gray + (source[p] - gray) * factor / 100);
            expected[p + 1] = Clamp(gray + (source[p + 1] - gray) * factor / 100);
            expected[p + 2] = Clamp(gray + (source[p + 2] - gray) * factor / 100);
            expected[p + 3] = source[p + 3];
        }

        Assert.Equal(expected, destination);
    }

    private static byte Clamp(int value) => value <= 0 ? (byte)0 : value >= 255 ? (byte)255 : (byte)value;

    private static byte[] BuildSolid(int width, int height, byte r, byte g, byte b, byte a = 255)
    {
        var rgba = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            rgba[i * 4] = r;
            rgba[i * 4 + 1] = g;
            rgba[i * 4 + 2] = b;
            rgba[i * 4 + 3] = a;
        }

        return rgba;
    }

    [Fact]
    public void Hue_Zero_IsIdentity()
    {
        var source = BuildSolid(2, 2, 200, 100, 50, 111);
        var destination = new byte[source.Length];
        Assert.True(ImageOps.Hue(new ImageView(source, 2, 2, 8, PixelFormat.Rgba32), destination, 8, new HueOptions { Degrees = 0 }, out var error), error.ToString());
        Assert.Equal(source, destination);
    }

    [Fact]
    public void Hue_180_SwapsRedAndCyan()
    {
        // 纯红旋转 180° 应接近青（色相 0° → 180°）。
        var source = BuildSolid(1, 1, 255, 0, 0);
        var destination = new byte[4];
        Assert.True(ImageOps.Hue(new ImageView(source, 1, 1, 4, PixelFormat.Rgba32), destination, 4, new HueOptions { Degrees = 180 }, out var error), error.ToString());
        Assert.True(destination[0] < 10, $"R 应接近 0，实际 {destination[0]}");
        Assert.True(destination[1] > 245, $"G 应接近 255，实际 {destination[1]}");
        Assert.True(destination[2] > 245, $"B 应接近 255，实际 {destination[2]}");
    }

    [Fact]
    public void Hue_OnGray_IsIdentity()
    {
        // 无彩色像素旋转色相无意义，应原样返回。
        var source = BuildSolid(1, 1, 128, 128, 128, 44);
        var destination = new byte[4];
        Assert.True(ImageOps.Hue(new ImageView(source, 1, 1, 4, PixelFormat.Rgba32), destination, 4, new HueOptions { Degrees = 120 }, out var error), error.ToString());
        Assert.Equal(source, destination);
    }

    [Fact]
    public void ColorBalance_AllZero_IsIdentity()
    {
        var source = BuildSolid(2, 2, 90, 140, 210, 200);
        var destination = new byte[source.Length];
        Assert.True(ImageOps.ColorBalance(new ImageView(source, 2, 2, 8, PixelFormat.Rgba32), destination, 8, ColorBalanceOptions.Default, out var error), error.ToString());
        Assert.Equal(source, destination);
    }

    [Fact]
    public void ColorBalance_ScalesEachChannelIndependently()
    {
        var source = BuildSolid(1, 1, 100, 100, 100);
        var destination = new byte[4];
        Assert.True(ImageOps.ColorBalance(new ImageView(source, 1, 1, 4, PixelFormat.Rgba32), destination, 4, new ColorBalanceOptions { Red = 50, Green = -50, Blue = 0 }, out var error), error.ToString());
        Assert.Equal(150, destination[0]);
        Assert.Equal(50, destination[1]);
        Assert.Equal(100, destination[2]);
    }

    [Fact]
    public void Colorize_ZeroSaturation_IsGrayscale()
    {
        var source = BuildSolid(1, 1, 200, 100, 50);
        var destination = new byte[4];
        Assert.True(ImageOps.Colorize(new ImageView(source, 1, 1, 4, PixelFormat.Rgba32), destination, 4, new ColorizeOptions { Hue = 120, Saturation = 0.0 }, out var error), error.ToString());
        Assert.Equal(destination[0], destination[1]);
        Assert.Equal(destination[0], destination[2]);
    }

    [Fact]
    public void Colorize_HueControlsDominantChannel()
    {
        // 色相 120°（绿）应让绿通道最大。
        var source = BuildSolid(1, 1, 200, 200, 200);
        var destination = new byte[4];
        Assert.True(ImageOps.Colorize(new ImageView(source, 1, 1, 4, PixelFormat.Rgba32), destination, 4, new ColorizeOptions { Hue = 120, Saturation = 1.0 }, out var error), error.ToString());
        Assert.True(destination[1] >= destination[0], $"G {destination[1]} 应 ≥ R {destination[0]}");
        Assert.True(destination[1] >= destination[2], $"G {destination[1]} 应 ≥ B {destination[2]}");
    }

    [Fact]
    public void Opacity_Hundred_IsIdentity_And_Zero_IsFullyTransparent()
    {
        var source = BuildSolid(2, 2, 10, 20, 30, 200);

        var identity = new byte[source.Length];
        Assert.True(ImageOps.Opacity(new ImageView(source, 2, 2, 8, PixelFormat.Rgba32), identity, 8, new OpacityOptions { Percent = 100 }, out var error), error.ToString());
        Assert.Equal(source, identity);

        var transparent = new byte[source.Length];
        Assert.True(ImageOps.Opacity(new ImageView(source, 2, 2, 8, PixelFormat.Rgba32), transparent, 8, new OpacityOptions { Percent = 0 }, out error), error.ToString());
        for (var i = 0; i < 4; i++)
        {
            Assert.Equal(0, transparent[i * 4 + 3]);
            // RGB 保持不变。
            Assert.Equal(source[i * 4], transparent[i * 4]);
        }
    }

    [Fact]
    public void Sigmoid_MonotonicAndMidpointAnchored()
    {
        var source = BuildSolid(1, 1, 128, 128, 128);
        var destination = new byte[4];
        Assert.True(ImageOps.Sigmoid(new ImageView(source, 1, 1, 4, PixelFormat.Rgba32), destination, 4, new SigmoidOptions { Contrast = 8, Midpoint = 0.5 }, out var error), error.ToString());
        // 拐点在中灰，128 映射应接近 128。
        Assert.InRange(destination[0], 125, 131);

        // 单调性：暗部更暗、亮部更亮。
        var dark = BuildSolid(1, 1, 64, 64, 64);
        var darkOut = new byte[4];
        Assert.True(ImageOps.Sigmoid(new ImageView(dark, 1, 1, 4, PixelFormat.Rgba32), darkOut, 4, new SigmoidOptions { Contrast = 8, Midpoint = 0.5 }, out error), error.ToString());
        Assert.True(darkOut[0] < 64, $"暗部应更暗，实际 {darkOut[0]}");

        var bright = BuildSolid(1, 1, 192, 192, 192);
        var brightOut = new byte[4];
        Assert.True(ImageOps.Sigmoid(new ImageView(bright, 1, 1, 4, PixelFormat.Rgba32), brightOut, 4, new SigmoidOptions { Contrast = 8, Midpoint = 0.5 }, out error), error.ToString());
        Assert.True(brightOut[0] > 192, $"亮部应更亮，实际 {brightOut[0]}");
    }

    [Theory]
    [InlineData(181.0)]
    [InlineData(-181.0)]
    public void HueOutOfRange_ThrowsAtConstruction(double degrees)
    {
        // ADR-027 三层规则：单字段值域错误在 init 抛，不进入入口。
        Assert.Throws<ArgumentOutOfRangeException>(() => new HueOptions { Degrees = degrees });
    }

    [Theory]
    [InlineData(101, 0, 0)]
    [InlineData(0, -101, 0)]
    [InlineData(0, 0, 101)]
    public void ColorBalanceOutOfRange_ThrowsAtConstruction(int red, int green, int blue)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ColorBalanceOptions { Red = red, Green = green, Blue = blue });
    }

    [Theory]
    [InlineData(101)]
    [InlineData(-1)]
    public void OpacityOutOfRange_ThrowsAtConstruction(int percent)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new OpacityOptions { Percent = percent });
    }

    [Theory]
    [InlineData(0.05, 0.5)]
    [InlineData(21.0, 0.5)]
    [InlineData(5.0, -0.1)]
    [InlineData(5.0, 1.1)]
    public void SigmoidOutOfRange_ThrowsAtConstruction(double contrast, double midpoint)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SigmoidOptions { Contrast = contrast, Midpoint = midpoint });
    }

    [Fact]
    public void ColorFilters_AreDeterministic()
    {
        var source = BuildSolid(5, 4, 170, 90, 40, 123);
        var first = new byte[source.Length];
        var second = new byte[source.Length];

        Assert.True(ImageOps.Hue(new ImageView(source, 5, 4, 20, PixelFormat.Rgba32), first, 20, new HueOptions { Degrees = 77 }, out var error), error.ToString());
        Assert.True(ImageOps.Hue(new ImageView(source, 5, 4, 20, PixelFormat.Rgba32), second, 20, new HueOptions { Degrees = 77 }, out error), error.ToString());
        Assert.Equal(first, second);

        Assert.True(ImageOps.Sigmoid(new ImageView(source, 5, 4, 20, PixelFormat.Rgba32), first, 20, new SigmoidOptions { Contrast = 12 }, out error), error.ToString());
        Assert.True(ImageOps.Sigmoid(new ImageView(source, 5, 4, 20, PixelFormat.Rgba32), second, 20, new SigmoidOptions { Contrast = 12 }, out error), error.ToString());
        Assert.Equal(first, second);
    }
}
