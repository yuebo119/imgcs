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
    public void EncodeOptions_QualityDefault_IsEightyFive()
    {
        Assert.Equal(85, new EncodeOptions().Quality);
        Assert.Equal(JpegSampling.Ycbcr420, new JpegEncodeOptions().Sampling);
    }
}
