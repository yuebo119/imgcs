using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Facade")]
public class ImageInfoSemanticsTests
{
    [Fact]
    public void Bmp32_ReportsEightBitsPerChannelAndAlpha()
    {
        var source = new byte[4 * 4];
        for (var i = 3; i < source.Length; i += 4) source[i] = 255;
        var destination = new byte[ImageCodec.GetMaxEncodedSize(2, 2, ImageFormat.Bmp)];
        Assert.True(ImageCodec.TryEncodeBmp(source, 2, 2, 8, new BmpEncodeOptions { Force32Bit = true }, destination, out var written, out var encodeError), encodeError.ToString());
        var encoded = destination.AsSpan(0, written).ToArray();

        Assert.True(ImageCodec.TryReadInfo(encoded, out var info, out var error, DecodeOptions.Default), error.ToString());
        Assert.Equal(8, info.BitsPerChannel);
        Assert.True(info.HasAlpha);
    }

    [Fact]
    public void Tga24_ReportsEightBitsPerChannel()
    {
        var source = new byte[4 * 4];
        for (var i = 3; i < source.Length; i += 4) source[i] = 255;
        var destination = new byte[ImageCodec.GetMaxEncodedSize(2, 2, ImageFormat.Tga)];
        Assert.True(ImageCodec.TryEncodeTga(source, 2, 2, 8, new TgaEncodeOptions { UseRle = false }, destination, out var written, out var encodeError), encodeError.ToString());
        var encoded = destination.AsSpan(0, written).ToArray();

        Assert.True(ImageCodec.TryReadInfo(encoded, out var info, out var error, DecodeOptions.Default), error.ToString());
        Assert.Equal(8, info.BitsPerChannel);
    }

    [Fact]
    public void GifInterlaced_ReportsInterlaced()
    {
        var source = new byte[4 * 4];
        for (var i = 3; i < source.Length; i += 4) source[i] = 255;
        var destination = new byte[ImageCodec.GetMaxEncodedSize(2, 2, ImageFormat.Gif)];
        Assert.True(ImageCodec.TryEncodeGif(source, 2, 2, 8, new GifEncodeOptions { Transparency = false }, destination, out var written, out var encodeError), encodeError.ToString());
        var encoded = destination.AsSpan(0, written).ToArray();
        var position = 13;
        if ((encoded[10] & 0x80) != 0) position += 3 * (1 << ((encoded[10] & 0x07) + 1));
        Assert.Equal(0x2C, encoded[position]);
        encoded[position + 9] |= 0x40;

        Assert.True(ImageCodec.TryReadInfo(encoded, out var info, out var error, DecodeOptions.Default), error.ToString());
        Assert.True(info.IsInterlaced);
    }

    [Fact]
    public void WebpLosslessOpaque_ReportsNoAlpha()
    {
        var source = new byte[4 * 4];
        for (var i = 3; i < source.Length; i += 4) source[i] = 255;
        var destination = new byte[ImageCodec.GetMaxEncodedSize(2, 2, ImageFormat.Webp)];
        Assert.True(ImageCodec.TryEncodeWebp(source, 2, 2, 8, destination, out var written, out var encodeError), encodeError.ToString());
        var encoded = destination.AsSpan(0, written).ToArray();

        Assert.True(ImageCodec.TryReadInfo(encoded, out var info, out var error, DecodeOptions.Default), error.ToString());
        Assert.False(info.HasAlpha);
    }
}
