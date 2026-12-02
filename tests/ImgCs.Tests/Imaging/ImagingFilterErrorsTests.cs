// 滤镜错误路径集中测试（ADR-017）：参数越界、布局不支持、容量不足、非法枚举值。
// 与各滤镜的功能测试分开，便于一眼看到「哪些输入会被拒绝、返回什么错误码」。
using ImgCs.Imaging;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Imaging")]
[Trait("Category", "imaging")]
public class ImagingFilterErrorsTests
{
    private const int Width = 4;
    private const int Height = 4;

    private static byte[] Source() => new byte[Width * Height * 4];

    [Fact]
    public void UndefinedPixelFormat_IsInvalidArgument()
    {
        var source = Source();
        var destination = new byte[source.Length];
        var bogus = (PixelFormat)200;

        Assert.False(ImageOps.Grayscale(source, Width, Height, Width * 4, destination, Width * 4, bogus, out var error));
        Assert.Equal(ProcessingError.InvalidArgument, error);

        Assert.False(ImageOps.GaussianBlur(source, Width, Height, Width * 4, destination, Width * 4, bogus, GaussianBlurOptions.Default, out error));
        Assert.Equal(ProcessingError.InvalidArgument, error);

        Assert.False(ImageOps.Pixelate(source, Width, Height, Width * 4, destination, Width * 4, bogus, PixelateOptions.Default, out error));
        Assert.Equal(ProcessingError.InvalidArgument, error);
    }

    [Fact]
    public void ZeroWidthOrHeight_IsInvalidArgument()
    {
        var source = Source();
        var destination = new byte[source.Length];

        Assert.False(ImageOps.Invert(source, 0, Height, 0, destination, Width * 4, PixelFormat.Rgba32, out var error));
        Assert.Equal(ProcessingError.InvalidArgument, error);

        Assert.False(ImageOps.Invert(source, Width, 0, Width * 4, destination, Width * 4, PixelFormat.Rgba32, out error));
        Assert.Equal(ProcessingError.InvalidArgument, error);
    }

    [Fact]
    public void StrideSmallerThanRow_IsInvalidArgument()
    {
        var source = Source();
        var destination = new byte[source.Length];

        // stride 小于 width*4。
        Assert.False(ImageOps.Invert(source, Width, Height, Width * 4 - 1, destination, Width * 4, PixelFormat.Rgba32, out var error));
        Assert.Equal(ProcessingError.InvalidArgument, error);

        // 目标 stride 同样校验。
        Assert.False(ImageOps.Invert(source, Width, Height, Width * 4, destination, Width * 4 - 1, PixelFormat.Rgba32, out error));
        Assert.Equal(ProcessingError.InvalidArgument, error);
    }

    [Fact]
    public void SourceTooShort_IsDestinationTooSmall()
    {
        // 注意：源缓冲不足时报 DestinationTooSmall 是既有约定（Ensure 同时用于源与目标）。
        var source = new byte[Width * Height * 4 - 1];
        var destination = new byte[Width * Height * 4];
        Assert.False(ImageOps.Invert(source, Width, Height, Width * 4, destination, Width * 4, PixelFormat.Rgba32, out var error));
        Assert.Equal(ProcessingError.DestinationTooSmall, error);
    }

    [Fact]
    public void DestinationTooShort_IsDestinationTooSmall()
    {
        var source = Source();
        var destination = new byte[Width * Height * 4 - 1];
        Assert.False(ImageOps.Invert(source, Width, Height, Width * 4, destination, Width * 4, PixelFormat.Rgba32, out var error));
        Assert.Equal(ProcessingError.DestinationTooSmall, error);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void HueOptions_OutOfRange_IsInvalidArgument(int degrees)
    {
        // Hue 的范围是 -180..180，这里用 (degrees * 100) 造越界值。
        var source = Source();
        var destination = new byte[source.Length];
        Assert.False(ImageOps.Hue(source, Width, Height, Width * 4, destination, Width * 4, PixelFormat.Rgba32, new HueOptions { Degrees = degrees * 100 }, out var error));
        Assert.Equal(ProcessingError.InvalidArgument, error);
    }

    [Fact]
    public void HueOptions_NaN_IsInvalidArgument()
    {
        var source = Source();
        var destination = new byte[source.Length];
        Assert.False(ImageOps.Hue(source, Width, Height, Width * 4, destination, Width * 4, PixelFormat.Rgba32, new HueOptions { Degrees = double.NaN }, out var error));
        Assert.Equal(ProcessingError.InvalidArgument, error);
    }

    [Fact]
    public void ColorizeOptions_OutOfRange_IsInvalidArgument()
    {
        var source = Source();
        var destination = new byte[source.Length];

        Assert.False(ImageOps.Colorize(source, Width, Height, Width * 4, destination, Width * 4, PixelFormat.Rgba32, new ColorizeOptions { Hue = 400 }, out var error));
        Assert.Equal(ProcessingError.InvalidArgument, error);

        Assert.False(ImageOps.Colorize(source, Width, Height, Width * 4, destination, Width * 4, PixelFormat.Rgba32, new ColorizeOptions { Saturation = 1.5 }, out error));
        Assert.Equal(ProcessingError.InvalidArgument, error);

        Assert.False(ImageOps.Colorize(source, Width, Height, Width * 4, destination, Width * 4, PixelFormat.Rgba32, new ColorizeOptions { Saturation = -0.1 }, out error));
        Assert.Equal(ProcessingError.InvalidArgument, error);
    }

    [Fact]
    public void MaskOptions_UndefinedSource_IsInvalidArgument()
    {
        var source = Source();
        var destination = new byte[source.Length];
        Assert.False(ImageOps.Mask(source, Width, Height, Width * 4, source, Width * 4, destination, Width * 4, PixelFormat.Rgba32, new MaskOptions { Source = (MaskSource)9 }, out var error));
        Assert.Equal(ProcessingError.InvalidArgument, error);
    }

    [Fact]
    public void OverlayOptions_UndefinedBlendMode_IsInvalidArgument()
    {
        var source = Source();
        var destination = new byte[source.Length];
        Assert.False(ImageOps.Overlay(source, Width, Height, Width * 4, source, Width * 4, destination, Width * 4, PixelFormat.Rgba32, new OverlayOptions { Mode = (BlendMode)9 }, out var error));
        Assert.Equal(ProcessingError.InvalidArgument, error);
    }

    [Fact]
    public void MaskOptions_OpacityOutOfRange_IsInvalidArgument()
    {
        var source = Source();
        var destination = new byte[source.Length];
        Assert.False(ImageOps.Mask(source, Width, Height, Width * 4, source, Width * 4, destination, Width * 4, PixelFormat.Rgba32, new MaskOptions { Opacity = 101 }, out var error));
        Assert.Equal(ProcessingError.InvalidArgument, error);
    }

    [Fact]
    public void ErrorPaths_DoNotWriteDestination()
    {
        // 参数校验在写入之前完成：失败时目标缓冲应保持原样。
        var source = Source();
        var destination = new byte[Width * Height * 4];
        Array.Fill(destination, (byte)0x5A);

        Assert.False(ImageOps.Brightness(source, Width, Height, Width * 4, destination, Width * 4, PixelFormat.Rgba32, new BrightnessOptions { Percent = 200 }, out _));
        foreach (var value in destination) Assert.Equal(0x5A, value);
    }

    [Fact]
    public void Gray8ColorFilters_ReportUnsupportedFeature()
    {
        var source = new byte[Width * Height];
        var destination = new byte[source.Length];

        Assert.False(ImageOps.Hue(source, Width, Height, Width, destination, Width, PixelFormat.Gray8, HueOptions.Default, out var error));
        Assert.Equal(ProcessingError.UnsupportedFeature, error);

        Assert.False(ImageOps.Colorize(source, Width, Height, Width, destination, Width, PixelFormat.Gray8, ColorizeOptions.Default, out error));
        Assert.Equal(ProcessingError.UnsupportedFeature, error);

        Assert.False(ImageOps.ColorBalance(source, Width, Height, Width, destination, Width, PixelFormat.Gray8, ColorBalanceOptions.Default, out error));
        Assert.Equal(ProcessingError.UnsupportedFeature, error);
    }

    [Fact]
    public void ThreeChannelLayouts_OpacityReportsUnsupportedFeature()
    {
        foreach (var format in new[] { PixelFormat.Rgb24, PixelFormat.Bgr24 })
        {
            var source = new byte[Width * Height * 3];
            var destination = new byte[source.Length];
            Assert.False(ImageOps.Opacity(source, Width, Height, Width * 3, destination, Width * 3, format, OpacityOptions.Default, out var error));
            Assert.Equal(ProcessingError.UnsupportedFeature, error);
        }
    }
}
