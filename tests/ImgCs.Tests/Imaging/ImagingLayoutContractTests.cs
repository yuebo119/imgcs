// 几何与量化的布局契约（ADR-023）：几何内核按 4 字节通道独立处理，
// 接受 Rgba32 与 Bgra32；其它布局必须显式拒绝，不得静默按 4 字节解释。
// 量化器按 RGBA 顺序取色，Bgra32 会换色，单独拒绝。
using ImgCs.Imaging;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Imaging")]
[Trait("Category", "imaging")]
public class ImagingLayoutContractTests
{
    private const int Width = 4;
    private const int Height = 4;

    private static int BytesPerPixel(PixelFormat format) => format switch
    {
        PixelFormat.Rgba32 or PixelFormat.Bgra32 => 4,
        PixelFormat.Rgb24 or PixelFormat.Bgr24 => 3,
        PixelFormat.Gray8 => 1,
        PixelFormat.Rgba64 => 8,
        PixelFormat.Rgb48 => 6,
        PixelFormat.Gray16 => 2,
        _ => 0,
    };

    private static byte[] Source(PixelFormat format)
    {
        var length = Width * Height * BytesPerPixel(format);
        var pixels = new byte[length];
        for (var i = 0; i < length; i++)
        {
            pixels[i] = (byte)(i * 37 + 11);
        }

        return pixels;
    }

    [Theory]
    [InlineData(PixelFormat.Rgb24)]
    [InlineData(PixelFormat.Bgr24)]
    [InlineData(PixelFormat.Gray8)]
    [InlineData(PixelFormat.Rgba64)]
    [InlineData(PixelFormat.Rgb48)]
    [InlineData(PixelFormat.Gray16)]
    public void Resize_RejectsNonFourByteLayouts(PixelFormat format)
    {
        var bpp = BytesPerPixel(format);
        var source = Source(format);
        var destination = new byte[Width * Height * 4];

        Assert.False(ImageOps.Resize(
            new ImageView(source, Width, Height, Width * bpp, format),
            destination, Width, Height, Width * 4, ResizeOptions.Default, out var error));
        Assert.Equal(ProcessingError.UnsupportedFeature, error);
    }

    [Theory]
    [InlineData(PixelFormat.Rgb24)]
    [InlineData(PixelFormat.Gray8)]
    [InlineData(PixelFormat.Rgba64)]
    [InlineData(PixelFormat.Rgb48)]
    public void Crop_RejectsNonFourByteLayouts(PixelFormat format)
    {
        var bpp = BytesPerPixel(format);
        var source = Source(format);
        var destination = new byte[2 * 2 * 4];

        Assert.False(ImageOps.Crop(
            new ImageView(source, Width, Height, Width * bpp, format),
            1, 1, 2, 2, destination, 2 * 4, out var error));
        Assert.Equal(ProcessingError.UnsupportedFeature, error);
    }

    [Theory]
    [InlineData(PixelFormat.Bgr24)]
    [InlineData(PixelFormat.Gray16)]
    public void Transform_RejectsNonFourByteLayouts(PixelFormat format)
    {
        var bpp = BytesPerPixel(format);
        var source = Source(format);
        var destination = new byte[Width * Height * 4];

        Assert.False(ImageOps.Transform(
            new ImageView(source, Width, Height, Width * bpp, format),
            destination, Width * 4, new TransformOptions { RotateDegrees = 90 },
            out _, out _, out var error));
        Assert.Equal(ProcessingError.UnsupportedFeature, error);
    }

    [Theory]
    [InlineData(PixelFormat.Rgb24)]
    [InlineData(PixelFormat.Rgba64)]
    public void Rotate_RejectsNonFourByteLayouts(PixelFormat format)
    {
        var bpp = BytesPerPixel(format);
        var source = Source(format);
        var destination = new byte[Width * Height * 4 * 4];

        Assert.False(ImageOps.Rotate(
            new ImageView(source, Width, Height, Width * bpp, format),
            destination, Width * 4, RotateOptions.Default,
            out _, out _, out var error));
        Assert.Equal(ProcessingError.UnsupportedFeature, error);
    }

    [Fact]
    public void Quantize_RejectsBgra32()
    {
        var source = Source(PixelFormat.Bgra32);

        Assert.False(ImageOps.Quantize(
            new ImageView(source, Width, Height, Width * 4, PixelFormat.Bgra32),
            QuantizeOptions.Default, out _, out var error));
        Assert.Equal(ProcessingError.UnsupportedFeature, error);
    }

    [Fact]
    public void Crop_Bgra32_PreservesBytes()
    {
        var source = Source(PixelFormat.Bgra32);
        var destination = new byte[2 * 2 * 4];

        Assert.True(ImageOps.Crop(
            new ImageView(source, Width, Height, Width * 4, PixelFormat.Bgra32),
            1, 1, 2, 2, destination, 2 * 4, out var error), error.ToString());

        for (var row = 0; row < 2; row++)
        {
            for (var col = 0; col < 2; col++)
            {
                var expected = ((1 + row) * Width + (1 + col)) * 4;
                var actual = (row * 2 + col) * 4;
                for (var c = 0; c < 4; c++)
                {
                    Assert.Equal(source[expected + c], destination[actual + c]);
                }
            }
        }
    }

    [Fact]
    public void Pad_Bgra32_WritesBackgroundInLayoutOrder()
    {
        var source = Source(PixelFormat.Bgra32);
        var destination = new byte[6 * 6 * 4];

        Assert.True(ImageOps.Pad(
            new ImageView(source, Width, Height, Width * 4, PixelFormat.Bgra32),
            destination, 6, 6, 6 * 4,
            new PadOptions { Red = 10, Green = 20, Blue = 30, Alpha = 40 },
            out var error), error.ToString());

        // Bgra32 背景像素的字节序为 B,G,R,A。
        Assert.Equal(30, destination[0]);
        Assert.Equal(20, destination[1]);
        Assert.Equal(10, destination[2]);
        Assert.Equal(40, destination[3]);
    }

    [Fact]
    public void Resize_Rgba32_StillWritesPixels()
    {
        var source = Source(PixelFormat.Rgba32);
        var destination = new byte[2 * 2 * 4];

        Assert.True(ImageOps.Resize(
            new ImageView(source, Width, Height, Width * 4),
            destination, 2, 2, 2 * 4, ResizeOptions.Default, out var error), error.ToString());

        Assert.Contains(destination, b => b != 0);
    }
}
