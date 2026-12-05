// Imaging 逐像素滤镜与新增采样器的行为/错误路径测试。
using ImgCs.Imaging;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Imaging")]
[Trait("Category", "imaging")]
public class ImagingFilterTests
{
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
    public void Invert_ExactValues()
    {
        var source = BuildSolid(2, 2, 10, 200, 0, 77);
        var destination = new byte[source.Length];
        Assert.True(ImageOps.Invert(new ImageView(source, 2, 2, 8, PixelFormat.Rgba32), destination, 8, out var error), error.ToString());
        for (var i = 0; i < destination.Length; i += 4)
        {
            Assert.Equal(245, destination[i]);
            Assert.Equal(55, destination[i + 1]);
            Assert.Equal(255, destination[i + 2]);
            Assert.Equal(77, destination[i + 3]);
        }
    }

    [Fact]
    public void Grayscale_UsesBt601Luma()
    {
        var source = BuildSolid(1, 1, 100, 150, 200);
        var destination = new byte[4];
        Assert.True(ImageOps.Grayscale(new ImageView(source, 1, 1, 4, PixelFormat.Rgba32), destination, 4, out var error), error.ToString());
        var expected = (byte)((299 * 100 + 587 * 150 + 114 * 200 + 500) / 1000);
        Assert.Equal(expected, destination[0]);
        Assert.Equal(expected, destination[1]);
        Assert.Equal(expected, destination[2]);
        Assert.Equal(255, destination[3]);
    }

    [Fact]
    public void Brightness_OffsetsAndClamps()
    {
        var source = BuildSolid(1, 1, 100, 100, 100);
        var destination = new byte[4];
        Assert.True(ImageOps.Brightness(new ImageView(source, 1, 1, 4, PixelFormat.Rgba32), destination, 4, new BrightnessOptions { Percent = 20 }, out var error), error.ToString());
        Assert.Equal(151, destination[0]);

        Assert.True(ImageOps.Brightness(new ImageView(source, 1, 1, 4, PixelFormat.Rgba32), destination, 4, new BrightnessOptions { Percent = 100 }, out error), error.ToString());
        Assert.Equal(255, destination[0]);

        Assert.True(ImageOps.Brightness(new ImageView(source, 1, 1, 4, PixelFormat.Rgba32), destination, 4, new BrightnessOptions { Percent = -100 }, out error), error.ToString());
        Assert.Equal(0, destination[0]);
    }

    [Fact]
    public void Contrast_Extremes()
    {
        var source = BuildSolid(1, 1, 160, 160, 160);
        var destination = new byte[4];

        Assert.True(ImageOps.Contrast(new ImageView(source, 1, 1, 4, PixelFormat.Rgba32), destination, 4, new ContrastOptions { Percent = 0 }, out var error), error.ToString());
        Assert.Equal(160, destination[0]);

        Assert.True(ImageOps.Contrast(new ImageView(source, 1, 1, 4, PixelFormat.Rgba32), destination, 4, new ContrastOptions { Percent = -100 }, out error), error.ToString());
        Assert.Equal(128, destination[0]);

        Assert.True(ImageOps.Contrast(new ImageView(source, 1, 1, 4, PixelFormat.Rgba32), destination, 4, new ContrastOptions { Percent = 100 }, out error), error.ToString());
        Assert.Equal(192, destination[0]);
    }

    [Fact]
    public void Saturation_MinusHundred_IsGrayscale()
    {
        var source = BuildSolid(1, 1, 200, 50, 100);
        var destination = new byte[4];
        Assert.True(ImageOps.Saturation(new ImageView(source, 1, 1, 4, PixelFormat.Rgba32), destination, 4, new SaturationOptions { Percent = -100 }, out var error), error.ToString());
        Assert.Equal(destination[0], destination[1]);
        Assert.Equal(destination[0], destination[2]);
        Assert.Equal(255, destination[3]);
    }

    [Fact]
    public void Gamma_OneIsIdentity_AndDirection()
    {
        var source = BuildSolid(1, 1, 64, 128, 192);
        var identity = new byte[4];
        Assert.True(ImageOps.Gamma(new ImageView(source, 1, 1, 4, PixelFormat.Rgba32), identity, 4, new GammaOptions { Gamma = 1.0 }, out var error), error.ToString());
        Assert.Equal(source, identity);

        var brighter = new byte[4];
        Assert.True(ImageOps.Gamma(new ImageView(source, 1, 1, 4, PixelFormat.Rgba32), brighter, 4, new GammaOptions { Gamma = 2.0 }, out error), error.ToString());
        Assert.True(brighter[1] > 128);

        var darker = new byte[4];
        Assert.True(ImageOps.Gamma(new ImageView(source, 1, 1, 4, PixelFormat.Rgba32), darker, 4, new GammaOptions { Gamma = 0.5 }, out error), error.ToString());
        Assert.True(darker[1] < 128);
    }

    [Fact]
    public void Sepia_IsDeterministicAndAlphaPreserved()
    {
        var source = BuildSolid(3, 2, 120, 90, 60, 33);
        var first = new byte[source.Length];
        var second = new byte[source.Length];
        Assert.True(ImageOps.Sepia(new ImageView(source, 3, 2, 12, PixelFormat.Rgba32), first, 12, out var error), error.ToString());
        Assert.True(ImageOps.Sepia(new ImageView(source, 3, 2, 12, PixelFormat.Rgba32), second, 12, out error), error.ToString());
        Assert.Equal(first, second);
        for (var i = 0; i < first.Length; i += 4) Assert.Equal(33, first[i + 3]);
    }

    [Theory]
    [InlineData(101)]
    [InlineData(-101)]
    public void PercentOutOfRange_IsInvalidArgument(int percent)
    {
        var source = BuildSolid(1, 1, 10, 20, 30);
        var destination = new byte[4];
        Assert.False(ImageOps.Brightness(new ImageView(source, 1, 1, 4, PixelFormat.Rgba32), destination, 4, new BrightnessOptions { Percent = percent }, out var error));
        Assert.Equal(ProcessingError.InvalidArgument, error);
        Assert.False(ImageOps.Contrast(new ImageView(source, 1, 1, 4, PixelFormat.Rgba32), destination, 4, new ContrastOptions { Percent = percent }, out error));
        Assert.Equal(ProcessingError.InvalidArgument, error);
        Assert.False(ImageOps.Saturation(new ImageView(source, 1, 1, 4, PixelFormat.Rgba32), destination, 4, new SaturationOptions { Percent = percent }, out error));
        Assert.Equal(ProcessingError.InvalidArgument, error);
    }

    [Theory]
    [InlineData(0.05)]
    [InlineData(11.0)]
    public void GammaOutOfRange_IsInvalidArgument(double gamma)
    {
        var source = BuildSolid(1, 1, 10, 20, 30);
        var destination = new byte[4];
        Assert.False(ImageOps.Gamma(new ImageView(source, 1, 1, 4, PixelFormat.Rgba32), destination, 4, new GammaOptions { Gamma = gamma }, out var error));
        Assert.Equal(ProcessingError.InvalidArgument, error);
    }

    [Fact]
    public void UnknownResampler_IsUnsupportedFeature()
    {
        var source = BuildSolid(4, 4, 10, 20, 30);
        var destination = new byte[2 * 2 * 4];
        Assert.False(ImageOps.Resize(new ImageView(source, 4, 4, 16), destination, 2, 2, 8, new ResizeOptions { Resampler = (ResamplerKind)99 }, out var error));
        Assert.Equal(ProcessingError.UnsupportedFeature, error);
    }
}
