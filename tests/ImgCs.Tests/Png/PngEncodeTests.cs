using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Png")]
[Trait("Category", "png")]
public class PngEncodeTests
{
    [Theory]
    [InlineData(1, 1)]
    [InlineData(7, 5)]
    [InlineData(32, 24)]
    [InlineData(64, 64)]
    public void RoundTrip_OursToOurs_IsByteExact(int width, int height)
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, width, height, 7);
        var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Png, null);
        var encoded = new byte[bound];
        Assert.True(ImageCodec.TryEncode(rgba, width, height, width * 4, ImageFormat.Png, null, encoded, out var written, out var error), error.ToString());

        var decoded = new byte[width * height * 4];
        Assert.True(ImageCodec.TryDecodeInto(encoded.AsSpan(0, written), decoded, width * 4, out var info, out var decodeError, DecodeOptions.Default), decodeError.ToString());
        Assert.Equal(width, info.Width);
        Assert.Equal(rgba, decoded);
    }

    [Fact]
    public void Encode_WhiteNoise_FitsMaxEncodedSize()
    {
        // 回归（2026-11-19）：白噪经 DEFLATE 编码膨胀（1920×1080 实测产物 10.37 MB ≈ raw×1.25；512×512 仅 ×1.0004，
        // 压缩器对大输入不回落 stored，膨胀率随尺寸变化，测试尺寸必须停在复现档）。旧上界 raw+常数 必炸 BufferTooSmall。
        const int width = 1920;
        const int height = 1080;
        var rgba = TestCorpus.Build(TestCorpusProfile.WhiteNoise, width, height, 1);
        var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Png, null);
        var encoded = new byte[bound];
        Assert.True(ImageCodec.TryEncode(rgba, width, height, width * 4, ImageFormat.Png, null, encoded, out var written, out var error), error.ToString());
        Assert.InRange(written, 1, bound);
    }

    [Fact]
    public void EncodedPng_IsReadableByReferenceDecoder()
    {
        const int width = 33;
        const int height = 29;
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 11);
        var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Png, null);
        var encoded = new byte[bound];
        Assert.True(ImageCodec.TryEncode(rgba, width, height, width * 4, ImageFormat.Png, new PngEncodeOptions { ColorType = PngColorType.Rgba }, encoded, out var written, out var error), error.ToString());

        var reference = PngFixtures.DecodeWithImageSharp(encoded.AsSpan(0, written).ToArray());
        Assert.Equal(rgba, reference);
    }

    [Fact]
    public void PaletteEncoding_PreservesTransparency()
    {
        const int width = 8;
        const int height = 8;
        var rgba = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            var color = i % 4;
            rgba[i * 4] = (byte)(color * 60);
            rgba[i * 4 + 1] = (byte)(color * 30);
            rgba[i * 4 + 2] = (byte)(255 - color * 50);
            rgba[i * 4 + 3] = color == 3 ? (byte)128 : (byte)255;
        }

        var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Png, null);
        var encoded = new byte[bound];
        Assert.True(ImageCodec.TryEncode(rgba, width, height, width * 4, ImageFormat.Png, new PngEncodeOptions { ColorType = PngColorType.Palette }, encoded, out var written, out var error), error.ToString());

        var reference = PngFixtures.DecodeWithImageSharp(encoded.AsSpan(0, written).ToArray());
        Assert.Equal(rgba, reference);
    }

    [Fact]
    public void PaletteWithTooManyColors_ReturnsCannotEncode()
    {
        const int width = 64;
        const int height = 64;
        var rgba = TestCorpus.Build(TestCorpusProfile.WhiteNoise, width, height, 3);
        var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Png, null);
        var encoded = new byte[bound];
        Assert.False(ImageCodec.TryEncode(rgba, width, height, width * 4, ImageFormat.Png, new PngEncodeOptions { ColorType = PngColorType.Palette }, encoded, out _, out var error));
        Assert.Equal(EncodeError.CannotEncode, error);
    }

    [Fact]
    public void BufferTooSmall_ReportsRequiredSize()
    {
        const int width = 16;
        const int height = 16;
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, width, height, 5);
        var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Png, null);
        var tooSmall = new byte[8];
        Assert.False(ImageCodec.TryEncode(rgba, width, height, width * 4, ImageFormat.Png, null, tooSmall, out var required, out var error));
        Assert.Equal(EncodeError.BufferTooSmall, error);
        Assert.True(required > tooSmall.Length);
        Assert.True(required <= bound);
    }

    [Fact]
    public void EncodingIsDeterministic()
    {
        const int width = 24;
        const int height = 18;
        var rgba = TestCorpus.Build(TestCorpusProfile.TextLike, width, height, 9);
        var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Png, null);
        var first = new byte[bound];
        var second = new byte[bound];
        Assert.True(ImageCodec.TryEncode(rgba, width, height, width * 4, ImageFormat.Png, null, first, out var firstLength, out _));
        Assert.True(ImageCodec.TryEncode(rgba, width, height, width * 4, ImageFormat.Png, null, second, out var secondLength, out _));
        Assert.Equal(firstLength, secondLength);
        Assert.Equal(first.AsSpan(0, firstLength).ToArray(), second.AsSpan(0, secondLength).ToArray());
    }

    [Fact]
    public void AutoColorType_ReducesGrayAndOpaqueInputs()
    {
        const int width = 8;
        const int height = 8;

        var gray = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            var v = (byte)(i * 3);
            gray[i * 4] = v;
            gray[i * 4 + 1] = v;
            gray[i * 4 + 2] = v;
            gray[i * 4 + 3] = 255;
        }

        // 64 色灰度：调色板 8 位与灰度 8 位每像素字节数相等，保持灰度（省 PLTE 块）
        Assert.Equal(0, EncodedColorType(gray, width, height));

        var rgb = (byte[])gray.Clone();
        rgb[0] = 200;
        // 64 色含彩：调色板 8 位（1 B/px）严格小于 RGB（3 B/px），Auto 切调色板
        Assert.Equal(3, EncodedColorType(rgb, width, height));

        var rgba = (byte[])rgb.Clone();
        rgba[3] = 128;
        // 65 色含彩带 alpha：调色板 8 位 + tRNS（1 B/px）严格小于 RGBA（4 B/px）
        Assert.Equal(3, EncodedColorType(rgba, width, height));

        // 两色文本类：调色板位深收窄到 1 位（2026-11-20 起 Auto 的最小可逆形态裁决）
        var twoColor = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            var dark = i % 3 == 0;
            twoColor[i * 4] = (byte)(dark ? 20 : 250);
            twoColor[i * 4 + 1] = (byte)(dark ? 20 : 250);
            twoColor[i * 4 + 2] = (byte)(dark ? 24 : 248);
            twoColor[i * 4 + 3] = 255;
        }

        var encoded = new byte[ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Png, null)];
        Assert.True(ImageCodec.TryEncode(twoColor, width, height, width * 4, ImageFormat.Png, null, encoded, out var written, out var error), error.ToString());
        Assert.Equal(3, encoded[25]);
        Assert.Equal(1, encoded[24]); // IHDR 位深 1

        // 产物可解码且逐像素一致（1 位索引行滤波往返）
        var decoded = new byte[width * height * 4];
        Assert.True(ImageCodec.TryDecodeInto(encoded.AsSpan(0, written), decoded, width * 4, out _, out var decodeError, DecodeOptions.Default), decodeError.ToString());
        Assert.Equal(twoColor, decoded);

        // 3 色覆盖 2 位打包档（17-256 色的 4/8 位档由显式 Palette 用例与 Auto 彩色断言覆盖）
        var threeColor = new byte[width * height * 4];
        var palette3 = new byte[] { 10, 90, 200 };
        for (var i = 0; i < width * height; i++)
        {
            threeColor[i * 4] = palette3[i % 3];
            threeColor[i * 4 + 1] = palette3[(i + 1) % 3];
            threeColor[i * 4 + 2] = palette3[(i + 2) % 3];
            threeColor[i * 4 + 3] = 255;
        }

        var encoded3 = new byte[ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Png, null)];
        Assert.True(ImageCodec.TryEncode(threeColor, width, height, width * 4, ImageFormat.Png, null, encoded3, out var written3, out _), "3 色编码失败");
        Assert.Equal(3, encoded3[25]);
        Assert.Equal(2, encoded3[24]); // IHDR 位深 2
        var decoded3 = new byte[width * height * 4];
        Assert.True(ImageCodec.TryDecodeInto(encoded3.AsSpan(0, written3), decoded3, width * 4, out _, out var decodeError3, DecodeOptions.Default), decodeError3.ToString());
        Assert.Equal(threeColor, decoded3);
    }

    private static int EncodedColorType(byte[] rgba, int width, int height)
    {
        var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Png, null);
        var encoded = new byte[bound];
        Assert.True(ImageCodec.TryEncode(rgba, width, height, width * 4, ImageFormat.Png, null, encoded, out _, out var error), error.ToString());
        return encoded[25]; // IHDR 色型字节：8 签名 + 4 长度 + 4 类型 + 8 宽高 + 1 位深
    }
}
