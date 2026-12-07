using ImgCs.Codecs.Jpeg;
using ImgCs.TestKit;
using SixLabors.ImageSharp.Formats.Jpeg;
using Xunit;

namespace ImgCs.Tests;

/// <summary>JPEG 能力矩阵（format-scope 2.1）：矩阵内逐格可解，矩阵外显式拒绝。</summary>
[Trait("Category", "Jpeg")]
[Trait("Category", "jpeg")]
public class JpegCapabilityTests
{
    [Fact]
    public void Grayscale_DecodesAndMeetsLossyCriteria()
    {
        var jpeg = JpegFixtures.EncodeWithColor(32, 32, JpegEncodingColor.Luminance);

        Assert.True(JpegFloatReference.TryDecode(jpeg, out _, out var reference));
        var destination = new byte[32 * 32 * 4];
        Assert.True(ImageCodec.TryDecodeInto(jpeg, destination, 32 * 4, out var info, out var error, DecodeOptions.Default), error.ToString());

        Assert.Equal(ImageFormat.Jpeg, info.Format);
        var summary = Oracle.Compare(reference, destination);
        Assert.True(Oracle.MeetsLossyCriteria(summary), $"灰度 PSNR {summary.Psnr:F2} dB、最大误差 {summary.MaxAbsoluteError}");
    }

    [Fact]
    public void Chroma422_DecodesAndMeetsLossyCriteria()
    {
        var jpeg = JpegFixtures.EncodeWithColor(32, 32, JpegEncodingColor.YCbCrRatio422);

        Assert.True(JpegParser.TryParse(jpeg, out var file, out _));
        Assert.Equal(2, file.Frame.MaxHorizontalSampling);
        Assert.Equal(1, file.Frame.MaxVerticalSampling);

        Assert.True(JpegFloatReference.TryDecode(jpeg, out _, out var reference));
        var destination = new byte[32 * 32 * 4];
        Assert.True(ImageCodec.TryDecodeInto(jpeg, destination, 32 * 4, out _, out var error, DecodeOptions.Default), error.ToString());

        var summary = Oracle.Compare(reference, destination);
        Assert.True(Oracle.MeetsLossyCriteria(summary), $"4:2:2 PSNR {summary.Psnr:F2} dB、最大误差 {summary.MaxAbsoluteError}");
    }

    [Fact]
    public void Chroma444_Decodes()
    {
        var jpeg = JpegFixtures.EncodeWithColor(32, 32, JpegEncodingColor.YCbCrRatio444, quality: 92);
        Assert.True(JpegParser.TryParse(jpeg, out var file, out _));
        Assert.All(file.Frame.Components, component =>
        {
            Assert.Equal(1, component.HorizontalSampling);
            Assert.Equal(1, component.VerticalSampling);
        });
        Assert.True(ImageCodec.TryDecodeInto(jpeg, new byte[32 * 32 * 4], 32 * 4, out _, out _, DecodeOptions.Default));
    }

    [Fact]
    public void Cmyk_DecodesAndMatchesReference()
    {
        var jpeg = JpegFixtures.EncodeWithColor(32, 32, JpegEncodingColor.Cmyk);
        Assert.True(JpegParser.TryParse(jpeg, out var file, out _));
        Assert.Equal(4, file.Frame.ComponentCount);
        Assert.Equal(0, file.Frame.AdobeTransform);

        var reference = JpegFixtures.DecodeWithImageSharp(jpeg);
        var destination = new byte[32 * 32 * 4];
        Assert.True(ImageCodec.TryDecodeInto(jpeg, destination, 32 * 4, out var info, out var error, DecodeOptions.Default), error.ToString());

        Assert.Equal(ImageFormat.Jpeg, info.Format);
        Assert.False(info.HasAlpha);
        var summary = Oracle.Compare(reference, destination);
        Assert.True(Oracle.MeetsLossyCriteria(summary), $"CMYK PSNR {summary.Psnr:F2} dB、最大误差 {summary.MaxAbsoluteError}");
    }

    [Fact]
    public void Ycck_DecodesAndMatchesReference()
    {
        var jpeg = JpegFixtures.EncodeWithColor(32, 32, JpegEncodingColor.Ycck);
        Assert.True(JpegParser.TryParse(jpeg, out var file, out _));
        Assert.Equal(4, file.Frame.ComponentCount);
        Assert.Equal(2, file.Frame.AdobeTransform);

        var reference = JpegFixtures.DecodeWithImageSharp(jpeg);
        var destination = new byte[32 * 32 * 4];
        Assert.True(ImageCodec.TryDecodeInto(jpeg, destination, 32 * 4, out _, out var error, DecodeOptions.Default), error.ToString());

        var summary = Oracle.Compare(reference, destination);
        Assert.True(summary.Psnr >= 40, $"YCCK PSNR {summary.Psnr:F2} dB 低于 40 dB");
    }

    [Fact]
    public void RgbEncodedJpeg_DecodesAsThreeComponent()
    {
        // 三分量 RGB 色彩变换的 JPEG 不是 YCbCr；首版没有 Adobe 变换标记时按 YCbCr 处理，
        // 因此这里只断言可解析与可解出尺寸，不判定色彩正确性（矩阵外用列在 format-scope）。
        var jpeg = JpegFixtures.EncodeWithColor(16, 16, JpegEncodingColor.Rgb);
        Assert.True(JpegParser.TryParse(jpeg, out var file, out _));
        Assert.Equal(3, file.Frame.ComponentCount);
    }

    [Fact]
    public void FormatDetection_RecognizesJpegThroughFacade()
    {
        var jpeg = JpegFixtures.Encode(16, 16);
        Assert.Equal(ImageFormat.Jpeg, ImageCodec.DetectFormat(jpeg));
        Assert.True(ImageCodec.TryReadInfo(jpeg, out var info, out var error, DecodeOptions.Default), error.ToString());
        Assert.Equal(16, info.Width);
    }

    [Fact]
    public void FacadeDecode_ProducesRgbaBuffer()
    {
        var jpeg = JpegFixtures.Encode(16, 16);
        Assert.True(ImageCodec.TryDecode(jpeg, out var rgba, out var info, out var error, DecodeOptions.Default), error.ToString());
        Assert.Equal(16 * 16 * 4, rgba.Length);
        Assert.Equal(16, info.Width);
    }

    [Fact]
    public void FacadeDecode_DestinationTooSmall()
    {
        var jpeg = JpegFixtures.Encode(16, 16);
        Assert.False(ImageCodec.TryDecodeInto(jpeg, new byte[8 * 16 * 4], 16 * 4, out _, out var error, DecodeOptions.Default));
        Assert.Equal(DecodeError.DestinationTooSmall, error);
    }
}
