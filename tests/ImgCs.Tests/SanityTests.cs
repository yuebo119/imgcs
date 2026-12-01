using ImgCs;
using Xunit;

namespace ImgCs.Tests;

public class SanityTests
{
    [Fact]
    public void ImageLimits_RejectsOversizeDimensions()
    {
        Assert.True(ImageLimits.IsValid(1920, 1080));
        Assert.False(ImageLimits.IsValid(0, 1080));
        Assert.False(ImageLimits.IsValid(65536, 1080));
        Assert.False(ImageLimits.IsValid(20000, 20000)); // 4 亿像素，超上限
    }

    [Fact]
    public void ImageInfo_RgbaByteCount_MatchesPixelCount()
    {
        var info = new ImageInfo(ImageFormat.Jpeg, 1920, 1080);
        Assert.Equal(1920L * 1080 * 4, info.RgbaByteCount);
        Assert.False(info.HasAlpha);
    }

    [Fact]
    public void ImageLimits_AcceptsExactHardBoundaries()
    {
        Assert.True(ImageLimits.IsValid(ImageLimits.MaxEdge, 1));
        Assert.True(ImageLimits.IsValid(10_000, 10_000));
        Assert.False(ImageLimits.IsValid(10_001, 10_000));
    }

    [Fact]
    public void ImageLimits_RejectsNegativeAndOverflowingDimensions()
    {
        Assert.False(ImageLimits.IsValid(-1, 1));
        Assert.False(ImageLimits.IsValid(1, -1));
        Assert.False(ImageLimits.IsValid(int.MaxValue, int.MaxValue));
        Assert.False(ImageLimits.IsValid(int.MinValue, int.MinValue));
    }

    [Fact]
    public void ImageInfo_RgbaByteCount_UsesLongArithmetic()
    {
        var info = new ImageInfo(ImageFormat.Png, int.MaxValue, 1);
        var expected = (long)int.MaxValue * 4;
        Assert.Equal(expected, info.RgbaByteCount);
        Assert.True(info.RgbaByteCount > int.MaxValue);
    }

    [Fact]
    public void EncodeOptions_QualityDefault_IsEightyFive()
    {
        Assert.Equal(85, new EncodeOptions().Quality);
        Assert.Equal(JpegSampling.Ycbcr420, new JpegEncodeOptions().Sampling);
    }
}
