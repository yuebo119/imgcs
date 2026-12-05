using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "CapabilityFill")]
[Trait("Category", "capabilityfill")]
public class CapabilityFillTests
{
    [Fact]
    public void PngBest_DecodesAndNotLarger()
    {
        const int width = 48;
        const int height = 32;
        var source = BuildGradient(width, height);

        var defaultBound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Png);
        var defaultProduct = new byte[defaultBound];
        Assert.True(ImageCodec.TryEncodePng(source, width, height, width * 4, PngEncodeOptions.Default, defaultProduct, out var defaultWritten, out var error), error.ToString());

        var bestProduct = new byte[defaultBound];
        Assert.True(ImageCodec.TryEncodePng(source, width, height, width * 4, new PngEncodeOptions { CompressionLevel = PngCompressionLevel.Best }, bestProduct, out var bestWritten, out error), error.ToString());

        Assert.True(bestWritten <= defaultWritten, $"Best {bestWritten} 字节大于 Default {defaultWritten} 字节");

        Assert.True(ImageCodec.TryDecode(defaultProduct.AsSpan(0, defaultWritten), out var defaultDecoded, out _, out var defaultDecodeError), defaultDecodeError.ToString());
        Assert.True(ImageCodec.TryDecode(bestProduct.AsSpan(0, bestWritten), out var bestDecoded, out _, out var bestDecodeError), bestDecodeError.ToString());
        Assert.Equal(source, defaultDecoded);
        Assert.Equal(source, bestDecoded);
    }

    [Fact]
    public void TiffLzw_RoundTripsAndIsReadableByIndependentDecoder()
    {
        const int width = 20;
        const int height = 12;
        var source = BuildGradient(width, height);

        var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Tiff);
        var product = new byte[bound];
        Assert.True(ImageCodec.TryEncodeTiff(source, width, height, width * 4, new TiffEncodeOptions { Compression = TiffCompression.Lzw }, product, out var written, out var error), error.ToString());

        var decoded = new byte[width * height * 4];
        Assert.True(ImageCodec.TryDecodeInto(product.AsSpan(0, written), decoded, width * 4, out var info, out var decodeError, DecodeOptions.Default), decodeError.ToString());
        Assert.Equal(ImageFormat.Tiff, info.Format);
        Assert.Equal(source, decoded);

        using var image = Image.Load<Rgba32>(product.AsSpan(0, written).ToArray());
        Assert.Equal(width, image.Width);
        Assert.Equal(height, image.Height);
        var pixels = new byte[width * height * 4];
        image.CopyPixelDataTo(pixels);
        Assert.Equal(source, pixels);
    }

    [Fact]
    public void TiffLzw_IsDeterministic()
    {
        const int width = 17;
        const int height = 9;
        var source = BuildGradient(width, height);
        var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Tiff);
        var first = new byte[bound];
        var second = new byte[bound];
        var options = new TiffEncodeOptions { Compression = TiffCompression.Lzw };
        Assert.True(ImageCodec.TryEncodeTiff(source, width, height, width * 4, options, first, out var firstWritten, out var error), error.ToString());
        Assert.True(ImageCodec.TryEncodeTiff(source, width, height, width * 4, options, second, out var secondWritten, out error), error.ToString());
        Assert.Equal(firstWritten, secondWritten);
        Assert.Equal(first.AsSpan(0, firstWritten).ToArray(), second.AsSpan(0, secondWritten).ToArray());
    }

    [Fact]
    public void TiffUnknownCompression_IsUnsupported()
    {
        const int width = 4;
        const int height = 4;
        var source = BuildGradient(width, height);

        // 未定义枚举值属编程错误，init 抛（ADR-027 三层规则）。
        Assert.Throws<ArgumentOutOfRangeException>(() => new TiffEncodeOptions { Compression = (TiffCompression)99 });

        // 已定义的档位仍可编码：LZW 编码是已落地能力。
        var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Tiff);
        var product = new byte[bound];
        Assert.True(ImageCodec.TryEncodeTiff(source, width, height, width * 4, new TiffEncodeOptions { Compression = TiffCompression.Lzw }, product, out _, out var error), error.ToString());
    }

    private static byte[] BuildGradient(int width, int height)
    {
        var rgba = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var offset = (y * width + x) * 4;
                rgba[offset] = (byte)(x * 5);
                rgba[offset + 1] = (byte)(y * 7);
                rgba[offset + 2] = (byte)((x + y) * 3);
                rgba[offset + 3] = 255;
            }
        }

        return rgba;
    }
}
