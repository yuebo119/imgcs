using ImgCs.Codecs.Jpeg;
using ImgCs.TestKit;
using SixLabors.ImageSharp.Formats.Jpeg;
using Xunit;

namespace ImgCs.Tests;

/// <summary>CMYK/YCCK JPEG 解码（ADR-033，FR-01）：4 分量基线/渐进/YCCK 到 RGBA8。</summary>
[Trait("Category", "Jpeg")]
[Trait("Category", "jpeg")]
public class JpegCmykTests
{
    [Theory]
    [InlineData(16)]
    [InlineData(256)]
    [InlineData(1024)]
    public void CmykBaseline_DecodesToSrgb(int size)
    {
        var jpeg = JpegFixtures.EncodeWithColor(size, size, JpegEncodingColor.Cmyk, quality: 90);
        Assert.True(JpegParser.TryParse(jpeg, out var file, out var parseError));
        Assert.Equal(4, file.Frame.ComponentCount);
        Assert.Equal(0, file.Frame.AdobeTransform);

        var reference = JpegFixtures.DecodeWithImageSharp(jpeg);
        var destination = new byte[size * size * 4];
        Assert.True(
            ImageCodec.TryDecodeInto(jpeg, destination, size * 4, out var info, out var error, DecodeOptions.Default),
            error.ToString());

        Assert.Equal(ImageFormat.Jpeg, info.Format);
        Assert.Equal(size, info.Width);
        Assert.False(info.HasAlpha);
        Assert.All(Enumerable.Range(0, size * size), pixel => Assert.Equal(255, destination[pixel * 4 + 3]));

        var summary = AssertCmykQuality(reference, destination);
        Assert.True(summary.Psnr >= 40, $"{size} CMYK PSNR {summary.Psnr:F2} dB");
    }

    /// <summary>FR-01 判据：与独立参考比 PSNR ≥ 40 dB、平均通道差 ≤ 2。</summary>
    private static DifferenceSummary AssertCmykQuality(byte[] reference, byte[] actual)
    {
        Assert.Equal(reference.Length, actual.Length);
        var summary = Oracle.Compare(reference, actual);
        long sum = 0;
        var count = 0;
        for (var i = 0; i < reference.Length; i++)
        {
            if ((i & 3) == 3) continue;
            sum += Math.Abs(reference[i] - actual[i]);
            count++;
        }

        var mean = (double)sum / count;
        Assert.True(summary.Psnr >= 40, $"PSNR {summary.Psnr:F2} dB 低于 40 dB");
        Assert.True(mean <= 2, $"平均通道差 {mean:F3} 超过 2");
        return summary;
    }

    [Fact]
    public void CmykProgressive_DecodesToSrgb()
    {
        var jpeg = JpegFixtures.ProgressiveCmykSample();
        Assert.True(JpegParser.TryParse(jpeg, out var file, out _));
        Assert.True(file.Frame.Progressive);
        Assert.Equal(4, file.Frame.ComponentCount);

        var reference = JpegFixtures.DecodeWithImageSharp(jpeg);
        var destination = new byte[64 * 64 * 4];
        Assert.True(ImageCodec.TryDecodeInto(jpeg, destination, 64 * 4, out _, out var error, DecodeOptions.Default), error.ToString());

        var summary = AssertCmykQuality(reference, destination);
        Assert.True(summary.Psnr >= 40, $"渐进 CMYK PSNR {summary.Psnr:F2} dB");
    }

    [Fact]
    public void Ycck_DecodesToSrgb()
    {
        var jpeg = JpegFixtures.EncodeWithColor(256, 256, JpegEncodingColor.Ycck, quality: 90);
        Assert.True(JpegParser.TryParse(jpeg, out var file, out _));
        Assert.Equal(2, file.Frame.AdobeTransform);

        var reference = JpegFixtures.DecodeWithImageSharp(jpeg);
        var destination = new byte[256 * 256 * 4];
        Assert.True(ImageCodec.TryDecodeInto(jpeg, destination, 256 * 4, out _, out var error, DecodeOptions.Default), error.ToString());

        var summary = AssertCmykQuality(reference, destination);
        Assert.True(summary.Psnr >= 40, $"YCCK PSNR {summary.Psnr:F2} dB");
    }

    [Fact]
    public void Cmyk_TryReadInfo_ReturnsSourceSize()
    {
        var jpeg = JpegFixtures.EncodeWithColor(64, 48, JpegEncodingColor.Cmyk);
        Assert.True(ImageCodec.TryReadInfo(jpeg, out var info, out var error, DecodeOptions.Default), error.ToString());
        Assert.Equal(ImageFormat.Jpeg, info.Format);
        Assert.Equal(64, info.Width);
        Assert.Equal(48, info.Height);
        Assert.Equal(8, info.BitsPerChannel);
        Assert.False(info.HasAlpha);
    }

    [Fact]
    public void Cmyk_ScaledDecode_IsExplicitlyUnsupported()
    {
        var jpeg = JpegFixtures.EncodeWithColor(32, 32, JpegEncodingColor.Cmyk);
        Assert.False(ImageCodec.TryDecodeInto(
            jpeg,
            new byte[16 * 16 * 4],
            16 * 4,
            out _,
            out var error,
            new DecodeOptions { ScaleDenom = 2 }));
        Assert.Equal(DecodeError.UnsupportedFeature, error);
    }
}
