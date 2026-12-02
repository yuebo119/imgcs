// TIFF 平铺编码测试：逐 tile 压缩、边缘补满、与条带解码结果逐字节一致。
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Tiff")]
[Trait("Category", "tiff")]
public class TiffTiledEncodeTests
{
    [Theory]
    [InlineData(TiffCompression.None, 16)]
    [InlineData(TiffCompression.None, 64)]
    [InlineData(TiffCompression.Deflate, 32)]
    [InlineData(TiffCompression.Lzw, 32)]
    public void TiledEncode_RoundTrips(TiffCompression compression, int tileWidth)
    {
        const int width = 37;
        const int height = 21;
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 31);
        var options = new TiffEncodeOptions { Tiling = true, TileWidth = tileWidth, Compression = compression };
        var encoded = Encode(rgba, width, height, options);

        var decoded = new byte[width * height * 4];
        Assert.True(ImageCodec.TryDecodeInto(encoded, decoded, width * 4, out var info, out var error, DecodeOptions.Default), error.ToString());
        Assert.Equal(width, info.Width);
        Assert.Equal(height, info.Height);
        Assert.Equal(rgba, decoded);
    }

    [Fact]
    public void TiledAndStrip_ProduceSamePixels()
    {
        const int width = 45;
        const int height = 29;
        var rgba = TestCorpus.Build(TestCorpusProfile.MixedPanels, width, height, 7);

        var strip = Encode(rgba, width, height, new TiffEncodeOptions { Compression = TiffCompression.Deflate });
        var tiled = Encode(rgba, width, height, new TiffEncodeOptions { Compression = TiffCompression.Deflate, Tiling = true, TileWidth = 32 });

        var stripPixels = new byte[width * height * 4];
        var tiledPixels = new byte[width * height * 4];
        Assert.True(ImageCodec.TryDecodeInto(strip, stripPixels, width * 4, out _, out var e1, DecodeOptions.Default), e1.ToString());
        Assert.True(ImageCodec.TryDecodeInto(tiled, tiledPixels, width * 4, out _, out var e2, DecodeOptions.Default), e2.ToString());
        Assert.Equal(stripPixels, tiledPixels);
        Assert.Equal(rgba, tiledPixels);
    }

    [Fact]
    public void TiledEncode_ProductFitsDeclaredBound()
    {
        const int width = 64;
        const int height = 48;
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 3);
        var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Tiff);
        var destination = new byte[bound];
        var options = new TiffEncodeOptions { Tiling = true, TileWidth = 16, Compression = TiffCompression.Deflate };
        Assert.True(ImageCodec.TryEncodeTiff(rgba, width, height, width * 4, options, destination, out var written, out var error), error.ToString());
        Assert.True(written <= bound);
    }

    [Theory]
    [InlineData(8)]
    [InlineData(24)]
    [InlineData(272)]
    public void InvalidTileWidth_IsRejected(int tileWidth)
    {
        const int width = 32;
        const int height = 32;
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 5);
        var options = new TiffEncodeOptions { Tiling = true, TileWidth = tileWidth };
        var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Tiff);
        var destination = new byte[bound];
        Assert.False(ImageCodec.TryEncodeTiff(rgba, width, height, width * 4, options, destination, out _, out var error));
        Assert.Equal(EncodeError.InvalidArgument, error);
    }

    private static byte[] Encode(byte[] rgba, int width, int height, in TiffEncodeOptions options)
    {
        var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Tiff);
        var destination = new byte[bound];
        Assert.True(ImageCodec.TryEncodeTiff(rgba, width, height, width * 4, options, destination, out var written, out var error), error.ToString());
        return destination.AsSpan(0, written).ToArray();
    }
}
