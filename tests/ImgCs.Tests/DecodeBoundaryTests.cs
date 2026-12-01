using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Facade")]
public class DecodeBoundaryTests
{
    private const int Width = 7;
    private const int Height = 5;

    public static TheoryData<ImageFormat> Formats => new()
    {
        ImageFormat.Jpeg,
        ImageFormat.Png,
        ImageFormat.Qoi,
        ImageFormat.Pbm,
        ImageFormat.Bmp,
        ImageFormat.Tga,
        ImageFormat.Gif,
        ImageFormat.Tiff,
        ImageFormat.Webp,
    };

    [Theory]
    [MemberData(nameof(Formats))]
    public void DecodeInto_ExactLastRowCapacity_Succeeds(ImageFormat format)
    {
        var encoded = Encode(format);
        var stride = Width * 4 + 3;
        var required = (long)stride * (Height - 1) + Width * 4;
        var destination = new byte[required];

        Assert.True(ImageCodec.TryDecodeInto(encoded, destination, stride, out var info, out var error, DecodeOptions.Default), error.ToString());
        Assert.Equal(format, info.Format);
        Assert.Equal(Width, info.Width);
        Assert.Equal(Height, info.Height);
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public void DecodeInto_OneByteShort_ReturnsDestinationTooSmall(ImageFormat format)
    {
        var encoded = Encode(format);
        var stride = Width * 4 + 3;
        var required = (long)stride * (Height - 1) + Width * 4;
        var destination = new byte[required - 1];

        Assert.False(ImageCodec.TryDecodeInto(encoded, destination, stride, out _, out var error, DecodeOptions.Default));
        Assert.Equal(DecodeError.DestinationTooSmall, error);
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public void DecodeInto_StrideBelowRowWidth_ReturnsDestinationTooSmall(ImageFormat format)
    {
        var encoded = Encode(format);
        var destination = new byte[Width * Height * 4 + 64];

        Assert.False(ImageCodec.TryDecodeInto(encoded, destination, Width * 4 - 1, out _, out var error, DecodeOptions.Default));
        Assert.Equal(DecodeError.DestinationTooSmall, error);
    }

    [Fact]
    public void DecodeInto_EmptyInput_ReturnsInvalidSignature()
    {
        Assert.False(ImageCodec.TryDecodeInto([], [], 0, out _, out var error, DecodeOptions.Default));
        Assert.Equal(DecodeError.InvalidSignature, error);
    }

    private static byte[] Encode(ImageFormat format)
    {
        var rgba = new byte[Width * Height * 4];
        for (var i = 0; i < rgba.Length; i += 4)
        {
            rgba[i] = 120;
            rgba[i + 1] = 140;
            rgba[i + 2] = 160;
            rgba[i + 3] = 255;
        }

        var maxSize = ImageCodec.GetMaxEncodedSize(Width, Height, format, null);
        var buffer = new byte[maxSize];
        Assert.True(ImageCodec.TryEncode(rgba, Width, Height, Width * 4, format, null, buffer, out var written, out var error), error.ToString());
        return buffer.AsSpan(0, written).ToArray();
    }
}
