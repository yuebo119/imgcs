// IR-06 6b（ADR-035）：JPEG 灰度直写。单分量源直接写亮度平面；彩色源回退中转。
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Jpeg")]
public class JpegGray8DirectTests
{
    private const int Width = 16;
    private const int Height = 12;

    [Fact]
    public void GrayJpeg_DirectMatchesRgbaIntermediate()
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, Width, Height, 43);
        var jpeg = new byte[ImageCodec.GetMaxEncodedSize(Width, Height, ImageFormat.Jpeg)];
        Assert.True(ImageCodec.TryEncodeJpeg(rgba, Width, Height, Width * 4, new JpegEncodeOptions { Sampling = JpegSampling.Grayscale }, jpeg, out var written, out var encodeError), encodeError.ToString());

        var direct = new byte[Width * Height];
        Assert.True(ImageCodec.TryDecodeInto(jpeg.AsSpan(0, written), direct, Width, out var info, out var error, new DecodeOptions { PixelFormat = PixelFormat.Gray8 }), error.ToString());
        Assert.True(info.IsGrayscale);

        Assert.True(ImageCodec.TryDecode(jpeg.AsSpan(0, written), out var viaRgba, out _, out var rgbaError), rgbaError.ToString());
        for (var i = 0; i < Width * Height; i++)
        {
            Assert.Equal(viaRgba[i * 4], direct[i]);
        }
    }

    [Fact]
    public void ColorJpeg_Rgb24DirectMatchesIntermediate()
    {
        AssertRgb24(new JpegEncodeOptions());
    }

    [Fact]
    public void GrayJpeg_Rgb24DirectMatchesIntermediate()
    {
        AssertRgb24(new JpegEncodeOptions { Sampling = JpegSampling.Grayscale });
    }

    [Fact]
    public void CmykJpeg_Rgb24DirectMatchesIntermediate()
    {
        var jpeg = JpegFixtures.EncodeWithColor(Width, Height, SixLabors.ImageSharp.Formats.Jpeg.JpegEncodingColor.Cmyk);

        var direct = new byte[Width * Height * 3];
        Assert.True(ImageCodec.TryDecodeInto(jpeg, direct, Width * 3, out _, out var error, new DecodeOptions { PixelFormat = PixelFormat.Rgb24 }), error.ToString());

        Assert.True(ImageCodec.TryDecode(jpeg, out var viaRgba, out _, out var rgbaError), rgbaError.ToString());
        for (var i = 0; i < Width * Height; i++)
        {
            Assert.Equal(viaRgba[i * 4], direct[i * 3]);
            Assert.Equal(viaRgba[i * 4 + 1], direct[i * 3 + 1]);
            Assert.Equal(viaRgba[i * 4 + 2], direct[i * 3 + 2]);
        }
    }

    [Fact]
    public void ColorJpeg_Gray8FallsBackToIntermediate()
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, Width, Height, 43);
        var jpeg = new byte[ImageCodec.GetMaxEncodedSize(Width, Height, ImageFormat.Jpeg)];
        Assert.True(ImageCodec.TryEncodeJpeg(rgba, Width, Height, Width * 4, JpegEncodeOptions.Default, jpeg, out var written, out var encodeError), encodeError.ToString());

        var direct = new byte[Width * Height];
        Assert.True(ImageCodec.TryDecodeInto(jpeg.AsSpan(0, written), direct, Width, out var info, out var error, new DecodeOptions { PixelFormat = PixelFormat.Gray8 }), error.ToString());
        Assert.False(info.IsGrayscale);

        Assert.True(ImageCodec.TryDecode(jpeg.AsSpan(0, written), out var viaRgba, out _, out var rgbaError), rgbaError.ToString());
        for (var i = 0; i < Width * Height; i++)
        {
            Assert.Equal(viaRgba[i * 4], direct[i]);
        }
    }

    private static void AssertRgb24(JpegEncodeOptions options)
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, Width, Height, 43);
        var jpeg = new byte[ImageCodec.GetMaxEncodedSize(Width, Height, ImageFormat.Jpeg)];
        Assert.True(ImageCodec.TryEncodeJpeg(rgba, Width, Height, Width * 4, options, jpeg, out var written, out var encodeError), encodeError.ToString());

        var direct = new byte[Width * Height * 3];
        Assert.True(ImageCodec.TryDecodeInto(jpeg.AsSpan(0, written), direct, Width * 3, out _, out var error, new DecodeOptions { PixelFormat = PixelFormat.Rgb24 }), error.ToString());

        Assert.True(ImageCodec.TryDecode(jpeg.AsSpan(0, written), out var viaRgba, out _, out var rgbaError), rgbaError.ToString());
        for (var i = 0; i < Width * Height; i++)
        {
            Assert.Equal(viaRgba[i * 4], direct[i * 3]);
            Assert.Equal(viaRgba[i * 4 + 1], direct[i * 3 + 1]);
            Assert.Equal(viaRgba[i * 4 + 2], direct[i * 3 + 2]);
        }
    }
}
