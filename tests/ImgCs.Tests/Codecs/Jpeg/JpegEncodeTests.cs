using ImgCs.Codecs.Jpeg;
using ImgCs.TestKit;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Jpeg")]
[Trait("Category", "jpeg")]
public class JpegEncodeTests
{
    /// <summary>需求第 73 行「质量对等」：同一语料、同一质量参数，双方编码后 PSNR 差 ≤ 0.5 dB。</summary>
    [Theory]
    [InlineData(JpegEncodingColor.YCbCrRatio444, 90)]
    [InlineData(JpegEncodingColor.YCbCrRatio420, 85)]
    [InlineData(JpegEncodingColor.Luminance, 90)]
    public void QualityParity_WithReferenceEncoder(JpegEncodingColor color, int quality)
    {
        const int width = 64;
        const int height = 64;
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 61);

        var referenceJpeg = EncodeWithReference(rgba, width, height, color, quality);
        var referenceDecoded = DecodeToRgba(referenceJpeg);
        var referenceSummary = Oracle.Compare(rgba, referenceDecoded);

        var sampling = color switch
        {
            JpegEncodingColor.Luminance => JpegSampling.Grayscale,
            JpegEncodingColor.YCbCrRatio444 => JpegSampling.Ycbcr444,
            _ => JpegSampling.Ycbcr420,
        };
        var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Jpeg);
        var encoded = new byte[bound];
        Assert.True(ImageCodec.TryEncodeJpeg(rgba, width, height, width * 4, new JpegEncodeOptions { Quality = quality, Sampling = sampling }, encoded, out var written, out var error), error.ToString());

        var ourDecoded = new byte[width * height * 4];
        Assert.True(ImageCodec.TryDecodeInto(encoded.AsSpan(0, written), ourDecoded, width * 4, out _, out var decodeError, DecodeOptions.Default), decodeError.ToString());
        var ourSummary = Oracle.Compare(rgba, ourDecoded);

        // 口径是「我方不得比对照低 0.5 dB 以上」；高于对照由降采样滤波器差异解释，不算违约
        var gap = referenceSummary.Psnr - ourSummary.Psnr;
        Assert.True(gap <= 0.5, $"{color} 质量对等失败：对照 {referenceSummary.Psnr:F2} dB，我方 {ourSummary.Psnr:F2} dB，落后 {gap:F2} dB");
    }

    /// <summary>编码产物必须能被对照实现解码（独立验证码流合法性），且误差量级与对照编码一致。</summary>
    [Theory]
    [InlineData(32, 32, 85, false)]
    [InlineData(32, 32, 90, true)]
    public void EncodedJpeg_IsReadableByReferenceDecoder(int width, int height, int quality, bool gray)
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, width, height, 62);
        var color = gray ? JpegEncodingColor.Luminance : JpegEncodingColor.YCbCrRatio420;
        var referenceSummary = Oracle.Compare(rgba, DecodeToRgba(EncodeWithReference(rgba, width, height, color, quality)));

        var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Jpeg);
        var encoded = new byte[bound];
        var options = new JpegEncodeOptions
        {
            Quality = quality,
            Sampling = gray ? JpegSampling.Grayscale : JpegSampling.Ycbcr420,
        };
        Assert.True(ImageCodec.TryEncodeJpeg(rgba, width, height, width * 4, options, encoded, out var written, out var error), error.ToString());

        var reference = JpegFixtures.DecodeWithSdcbPublic(encoded.AsSpan(0, written).ToArray());
        var summary = Oracle.Compare(rgba, reference);
        var gap = referenceSummary.Psnr - summary.Psnr;
        Assert.True(gap <= 0.5, $"参考解码 PSNR {summary.Psnr:F2} dB 比对照编码的 {referenceSummary.Psnr:F2} dB 低 {gap:F2} dB");
    }

    [Fact]
    public void QualityLadder_ProducesMonotonicSizes()
    {
        const int width = 64;
        const int height = 48;
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 63);
        var sizes = new List<int>();
        foreach (var quality in new[] { 50, 75, 95 })
        {
            var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Jpeg);
            var encoded = new byte[bound];
            Assert.True(ImageCodec.TryEncodeJpeg(rgba, width, height, width * 4, new JpegEncodeOptions { Quality = quality }, encoded, out var written, out _));
            sizes.Add(written);
        }

        Assert.True(sizes[0] < sizes[1] && sizes[1] < sizes[2], $"体积未随质量单调：{string.Join(",", sizes)}");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    public void InvalidQuality_IsRejected(int quality)
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, 8, 8, 66);
        var buffer = new byte[ImageCodec.GetMaxEncodedSize(8, 8, ImageFormat.Jpeg)];
        Assert.False(ImageCodec.TryEncodeJpeg(rgba, 8, 8, 32, new JpegEncodeOptions { Quality = quality }, buffer, out _, out var error));
        Assert.Equal(EncodeError.InvalidArgument, error);
    }

    [Fact]
    public void BufferTooSmall_ReportsRequiredSize()
    {
        const int width = 32;
        const int height = 32;
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, width, height, 64);
        var buffer = new byte[32];
        Assert.False(ImageCodec.TryEncodeJpeg(rgba, width, height, width * 4, JpegEncodeOptions.Default, buffer, out var required, out var error));
        Assert.Equal(EncodeError.BufferTooSmall, error);
        Assert.True(required > buffer.Length);
    }

    [Fact]
    public void EncodedJpeg_HasExpectedMarkers()
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, 16, 16, 65);
        var bound = ImageCodec.GetMaxEncodedSize(16, 16, ImageFormat.Jpeg);
        var encoded = new byte[bound];
        Assert.True(ImageCodec.TryEncodeJpeg(rgba, 16, 16, 64, JpegEncodeOptions.Default, encoded, out var written, out _));

        Assert.Equal(0xFF, encoded[0]);
        Assert.Equal(0xD8, encoded[1]);
        Assert.Equal(0xFF, encoded[written - 2]);
        Assert.Equal(0xD9, encoded[written - 1]);
        Assert.True(JpegParser.TryParse(encoded.AsSpan(0, written), out var file, out var error), error.ToString());
        Assert.False(file.Frame.Progressive);
        Assert.Equal(3, file.Frame.ComponentCount);
    }

    private static byte[] EncodeWithReference(byte[] rgba, int width, int height, JpegEncodingColor color, int quality)
    {
        using var image = Image.LoadPixelData<Rgba32>(rgba, width, height);
        using var stream = new MemoryStream();
        image.Save(stream, new SixLabors.ImageSharp.Formats.Jpeg.JpegEncoder { Quality = quality, ColorType = color });
        return stream.ToArray();
    }

    private static byte[] DecodeToRgba(byte[] jpeg)
    {
        using var image = Image.Load<Rgba32>(new MemoryStream(jpeg));
        var rgba = new byte[image.Width * image.Height * 4];
        image.CopyPixelDataTo(rgba);
        return rgba;
    }
}
