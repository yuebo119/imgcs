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

        Assert.False(ImageOps.Grayscale(new ImageView(source, Width, Height, Width * 4, bogus), destination, Width * 4, out var error));
        Assert.Equal(ProcessingError.InvalidArgument, error);

        Assert.False(ImageOps.GaussianBlur(new ImageView(source, Width, Height, Width * 4, bogus), destination, Width * 4, GaussianBlurOptions.Default, out error));
        Assert.Equal(ProcessingError.InvalidArgument, error);

        Assert.False(ImageOps.Pixelate(new ImageView(source, Width, Height, Width * 4, bogus), destination, Width * 4, PixelateOptions.Default, out error));
        Assert.Equal(ProcessingError.InvalidArgument, error);
    }

    [Fact]
    public void ZeroWidthOrHeight_IsInvalidArgument()
    {
        var source = Source();
        var destination = new byte[source.Length];

        Assert.False(ImageOps.Invert(new ImageView(source, 0, Height, 0, PixelFormat.Rgba32), destination, Width * 4, out var error));
        Assert.Equal(ProcessingError.InvalidArgument, error);

        Assert.False(ImageOps.Invert(new ImageView(source, Width, 0, Width * 4, PixelFormat.Rgba32), destination, Width * 4, out error));
        Assert.Equal(ProcessingError.InvalidArgument, error);
    }

    [Fact]
    public void StrideSmallerThanRow_IsInvalidArgument()
    {
        var source = Source();
        var destination = new byte[source.Length];

        // stride 小于 width*4。
        Assert.False(ImageOps.Invert(new ImageView(source, Width, Height, Width * 4 - 1, PixelFormat.Rgba32), destination, Width * 4, out var error));
        Assert.Equal(ProcessingError.InvalidArgument, error);

        // 目标 stride 同样校验。
        Assert.False(ImageOps.Invert(new ImageView(source, Width, Height, Width * 4, PixelFormat.Rgba32), destination, Width * 4 - 1, out error));
        Assert.Equal(ProcessingError.InvalidArgument, error);
    }

    [Fact]
    public void SourceTooShort_IsInvalidArgument()
    {
        // B-6：源缓冲不足是调用方给的源不完整，返回 InvalidArgument（与编码侧 SourceGuard 一致）；
        // 只有目标不足才是 DestinationTooSmall。
        var source = new byte[Width * Height * 4 - 1];
        var destination = new byte[Width * Height * 4];
        Assert.False(ImageOps.Invert(new ImageView(source, Width, Height, Width * 4, PixelFormat.Rgba32), destination, Width * 4, out var error));
        Assert.Equal(ProcessingError.InvalidArgument, error);
    }

    [Fact]
    public void DestinationTooShort_IsDestinationTooSmall()
    {
        var source = Source();
        var destination = new byte[Width * Height * 4 - 1];
        Assert.False(ImageOps.Invert(new ImageView(source, Width, Height, Width * 4, PixelFormat.Rgba32), destination, Width * 4, out var error));
        Assert.Equal(ProcessingError.DestinationTooSmall, error);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void HueOptions_OutOfRange_ThrowsAtConstruction(int degrees)
    {
        // Hue 的范围是 -180..180，构造时即拒绝（ADR-027 三层规则）。
        Assert.Throws<ArgumentOutOfRangeException>(() => new HueOptions { Degrees = degrees * 100 });
    }

    [Fact]
    public void HueOptions_NaN_ThrowsAtConstruction()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new HueOptions { Degrees = double.NaN });
    }

    [Fact]
    public void ColorizeOptions_OutOfRange_ThrowsAtConstruction()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ColorizeOptions { Hue = 400 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new ColorizeOptions { Saturation = 1.5 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new ColorizeOptions { Saturation = -0.1 });
    }

    [Fact]
    public void MaskOptions_UndefinedSource_ThrowsAtConstruction()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new MaskOptions { Source = (MaskSource)9 });
    }

    [Fact]
    public void OverlayOptions_UndefinedBlendMode_ThrowsAtConstruction()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new OverlayOptions { Mode = (BlendMode)9 });
    }

    [Fact]
    public void MaskOptions_OpacityOutOfRange_ThrowsAtConstruction()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new MaskOptions { Opacity = 101 });
    }

    [Fact]
    public void ErrorPaths_DoNotWriteDestination()
    {
        // 入口校验在写入之前完成：失败时目标缓冲应保持原样。
        // 选项值域错误现在由 init 抛出，这里用非法源 stride 触发入口级失败。
        var source = new byte[Width * Height * 4];
        var destination = new byte[Width * Height * 4];
        Array.Fill(destination, (byte)0x5A);

        Assert.False(ImageOps.Brightness(new ImageView(source, Width, Height, (Width * 4) - 1, PixelFormat.Rgba32), destination, Width * 4, BrightnessOptions.Default, out _));
        foreach (var value in destination) Assert.Equal(0x5A, value);
    }

    [Fact]
    public void Gray8ColorFilters_ReportUnsupportedFeature()
    {
        var source = new byte[Width * Height];
        var destination = new byte[source.Length];

        Assert.False(ImageOps.Hue(new ImageView(source, Width, Height, Width, PixelFormat.Gray8), destination, Width, HueOptions.Default, out var error));
        Assert.Equal(ProcessingError.UnsupportedFeature, error);

        Assert.False(ImageOps.Colorize(new ImageView(source, Width, Height, Width, PixelFormat.Gray8), destination, Width, ColorizeOptions.Default, out error));
        Assert.Equal(ProcessingError.UnsupportedFeature, error);

        Assert.False(ImageOps.ColorBalance(new ImageView(source, Width, Height, Width, PixelFormat.Gray8), destination, Width, ColorBalanceOptions.Default, out error));
        Assert.Equal(ProcessingError.UnsupportedFeature, error);
    }

    [Fact]
    public void ThreeChannelLayouts_OpacityReportsUnsupportedFeature()
    {
        foreach (var format in new[] { PixelFormat.Rgb24, PixelFormat.Bgr24 })
        {
            var source = new byte[Width * Height * 3];
            var destination = new byte[source.Length];
            Assert.False(ImageOps.Opacity(new ImageView(source, Width, Height, Width * 3, format), destination, Width * 3, OpacityOptions.Default, out var error));
            Assert.Equal(ProcessingError.UnsupportedFeature, error);
        }
    }
}
