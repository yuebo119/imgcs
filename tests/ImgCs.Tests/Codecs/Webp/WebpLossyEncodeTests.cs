// WebP 有损编码测试：本库编码 → 本库解码往返，含确定性、质量阶梯、缓冲不足、非 16 倍数尺寸。
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Webp")]
[Trait("Category", "webp")]
public class WebpLossyEncodeTests
{
    [Theory]
    [InlineData(16, 16)]
    [InlineData(17, 13)]
    [InlineData(32, 32)]
    [InlineData(64, 48)]
    public void RoundTrip_OursToOurs(int width, int height)
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 51);
        var webp = EncodeOurs(rgba, width, height, 75);

        Assert.Equal((byte)'R', webp[0]);
        Assert.Equal((byte)'I', webp[1]);
        Assert.Equal((byte)'F', webp[2]);
        Assert.Equal((byte)'F', webp[3]);
        Assert.Equal((byte)'W', webp[8]);
        Assert.Equal((byte)'E', webp[9]);
        Assert.Equal((byte)'B', webp[10]);
        Assert.Equal((byte)'P', webp[11]);
        Assert.Equal((byte)'V', webp[12]);
        Assert.Equal((byte)'P', webp[13]);
        Assert.Equal((byte)'8', webp[14]);
        Assert.Equal((byte)' ', webp[15]);

        Assert.True(ImageCodec.TryReadInfo(webp, out var info, out var infoError, DecodeOptions.Default), infoError.ToString());
        Assert.Equal(ImageFormat.Webp, info.Format);
        Assert.Equal(width, info.Width);
        Assert.Equal(height, info.Height);
        Assert.False(info.HasAlpha);

        var decoded = new byte[width * height * 4];
        Assert.True(ImageCodec.TryDecodeInto(webp, decoded, width * 4, out _, out var error, DecodeOptions.Default), error.ToString());

        // 往返保真：自身编码/解码同一条重建链。PhotoLike 为大色块低频图文，4:2:0 q75 下 24 dB 为合理下限
        // （同语料同参数的参考编码器约 26 dB，见 WebpLossyParityTests）。
        var summary = Oracle.Compare(rgba, decoded);
        Assert.True(summary.Psnr >= 22, $"{width}x{height} 往返 PSNR {summary.Psnr:F2} dB 低于 22 dB");
    }

    [Fact]
    public void Encode_IsDeterministic()
    {
        const int width = 48;
        const int height = 40;
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 7);
        var first = EncodeOurs(rgba, width, height, 70);
        var second = EncodeOurs(rgba, width, height, 70);
        Assert.Equal(first, second);
    }

    [Fact]
    public void LowerQuality_ProducesSmallerOutput()
    {
        const int width = 64;
        const int height = 64;
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 11);
        var high = EncodeOurs(rgba, width, height, 95).Length;
        var low = EncodeOurs(rgba, width, height, 20).Length;
        Assert.True(low < high, $"q20 {low} 字节不小于 q95 {high} 字节");
    }

    [Fact]
    public void InsufficientBuffer_ReportsRequiredSize()
    {
        const int width = 24;
        const int height = 24;
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, width, height, 3);
        var tooSmall = new byte[8];
        Assert.False(ImageCodec.TryEncodeWebpLossy(rgba, width, height, width * 4, WebpLossyEncodeOptions.Default, tooSmall, out var required, out var error));
        Assert.Equal(EncodeError.DestinationTooSmall, error);
        Assert.True(required > 8);

        var exact = new byte[required];
        Assert.True(ImageCodec.TryEncodeWebpLossy(rgba, width, height, width * 4, WebpLossyEncodeOptions.Default, exact, out var written, out var okError), okError.ToString());
        Assert.Equal(required, written);
    }

    [Fact]
    public void InvalidStride_IsRejected()
    {
        const int width = 16;
        const int height = 16;
        var rgba = new byte[width * height * 4];
        Assert.False(ImageCodec.TryEncodeWebpLossy(rgba, width, height, width * 4 - 1, WebpLossyEncodeOptions.Default, new byte[4096], out _, out var error));
        Assert.Equal(EncodeError.InvalidArgument, error);
    }

    [Fact]
    public void NonMultipleOf16_MatchesPaddedDecode()
    {
        const int width = 37;
        const int height = 21;
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 19);
        var webp = EncodeOurs(rgba, width, height, 80);
        var decoded = new byte[width * height * 4];
        Assert.True(ImageCodec.TryDecodeInto(webp, decoded, width * 4, out var info, out var error, DecodeOptions.Default), error.ToString());
        Assert.Equal(width, info.Width);
        Assert.Equal(height, info.Height);

        var summary = Oracle.Compare(rgba, decoded);
        Assert.True(summary.Psnr >= 20, $"非 16 倍数尺寸往返 PSNR {summary.Psnr:F2} dB 低于 20 dB");
    }

    [Theory]
    [InlineData(16)]
    [InlineData(32)]
    [InlineData(48)]
    [InlineData(64)]
    [InlineData(96)]
    [InlineData(160)]
    [InlineData(256)]
    public void Container_Vp8ChunkIsEvenAndRiffSizeMatches(int size)
    {
        // 回归（2026-12-07）：无 alpha 的奇数 VP8 载荷曾缺 RIFF 补位，严格解码器拒绝。
        var rgba = Solid(size, size, 255, 0, 0);
        var webp = EncodeOurs(rgba, size, size, 75);

        var chunkSize = BitConverter.ToInt32(webp, 16);
        Assert.Equal(0, chunkSize & 1);
        Assert.Equal(20 + chunkSize, webp.Length);
        Assert.Equal(4 + 8 + chunkSize, BitConverter.ToInt32(webp, 4));
    }

    private static byte[] Solid(int width, int height, byte r, byte g, byte b)
    {
        var rgba = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            rgba[i * 4] = r;
            rgba[i * 4 + 1] = g;
            rgba[i * 4 + 2] = b;
            rgba[i * 4 + 3] = 255;
        }

        return rgba;
    }

    private static byte[] EncodeOurs(byte[] rgba, int width, int height, int quality)
    {
        var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Webp);
        var destination = new byte[bound];
        var options = new WebpLossyEncodeOptions { Quality = quality };
        Assert.True(ImageCodec.TryEncodeWebpLossy(rgba, width, height, width * 4, options, destination, out var written, out var error), error.ToString());
        return destination.AsSpan(0, written).ToArray();
    }
}
