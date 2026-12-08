using ImgCs;
using Xunit;

namespace ImgCs.Tests;

public class SanityTests
{
    [Fact]
    public void DecodeOptions_RejectsOversizeDimensions()
    {
        Assert.True(DecodeOptions.Default.IsValid(1920, 1080));
        Assert.False(DecodeOptions.Default.IsValid(0, 1080));
        Assert.False(DecodeOptions.Default.IsValid(65536, 1080));
        Assert.False(DecodeOptions.Default.IsValid(20000, 20000)); // 4 亿像素，超上限
    }

    [Fact]
    public void ImageInfo_Rgba8ByteCount_MatchesPixelCount()
    {
        var info = new ImageInfo(ImageFormat.Jpeg, 1920, 1080);
        Assert.Equal(1920L * 1080 * 4, info.Rgba8ByteCount);
        Assert.False(info.HasAlpha);
    }

    [Fact]
    public void DecodeOptions_AcceptsExactHardBoundaries()
    {
        Assert.True(DecodeOptions.Default.IsValid(DecodeOptions.Default.MaxEdge, 1));
        Assert.True(DecodeOptions.Default.IsValid(10_000, 10_000));
        Assert.False(DecodeOptions.Default.IsValid(10_001, 10_000));
    }

    [Fact]
    public void DecodeOptions_RejectsNegativeAndOverflowingDimensions()
    {
        Assert.False(DecodeOptions.Default.IsValid(-1, 1));
        Assert.False(DecodeOptions.Default.IsValid(1, -1));
        Assert.False(DecodeOptions.Default.IsValid(int.MaxValue, int.MaxValue));
        Assert.False(DecodeOptions.Default.IsValid(int.MinValue, int.MinValue));
    }

    [Fact]
    public void ImageInfo_Rgba8ByteCount_UsesLongArithmetic()
    {
        var info = new ImageInfo(ImageFormat.Png, int.MaxValue, 1);
        var expected = (long)int.MaxValue * 4;
        Assert.Equal(expected, info.Rgba8ByteCount);
        Assert.True(info.Rgba8ByteCount > int.MaxValue);
    }

    [Fact]
    public void ImageSizeLimits_RejectsOversizeAndAcceptsExactBoundary()
    {
        // 变异回放的两个 limits 变异体以此用例为杀死判据（DecodeOptions.IsValid 自 ADR-035 起
        // 有自己的放宽语义，不再转发到 ImageSizeLimits）。
        Assert.True(ImageSizeLimits.IsValid(1920, 1080));
        Assert.False(ImageSizeLimits.IsValid(0, 1080));
        Assert.False(ImageSizeLimits.IsValid(-1, 1));
        Assert.False(ImageSizeLimits.IsValid(ImageSizeLimits.MaxEdge + 1, 1));
        Assert.True(ImageSizeLimits.IsValid(10_000, 10_000)); // 恰好等于像素上限
        Assert.False(ImageSizeLimits.IsValid(10_001, 10_000));
    }

    [Fact]
    public void EncodeOptions_Defaults_MatchFormatContracts()
    {
        Assert.Equal(85, JpegEncodeOptions.Default.Quality);
        Assert.Equal(JpegSampling.Ycbcr420, JpegEncodeOptions.Default.Sampling);
        Assert.Equal(PngColorType.Auto, PngEncodeOptions.Default.ColorType);
        Assert.Equal(ExrPixelType.Half, ExrEncodeOptions.Default.PixelType);
        Assert.Equal(ExrCompression.Zips, ExrEncodeOptions.Default.Compression);
        Assert.True(GifEncodeOptions.Default.Transparency);
        Assert.True(TgaEncodeOptions.Default.UseRle);
        Assert.Equal(TiffCompression.None, TiffEncodeOptions.Default.Compression);
        Assert.False(PbmEncodeOptions.Default.Ascii);
    }
}
