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
    public void DecodeInto_EmptyInput_ReturnsTruncated()
    {
        // S-14：空输入没有魔数可判定，按长度不足归类。
        Assert.False(ImageCodec.TryDecodeInto([], [], 0, out _, out var error, DecodeOptions.Default));
        Assert.Equal(DecodeError.Truncated, error);
    }

    private static bool TryEncode(byte[] rgba, ImageFormat format, byte[] destination, out int written, out EncodeError error)
    {
        return format switch
        {
            ImageFormat.Jpeg => ImageCodec.TryEncodeJpeg(rgba, Width, Height, Width * 4, JpegEncodeOptions.Default, destination, out written, out error),
            ImageFormat.Png => ImageCodec.TryEncodePng(rgba, Width, Height, Width * 4, PngEncodeOptions.Default, destination, out written, out error),
            ImageFormat.Gif => ImageCodec.TryEncodeGif(rgba, Width, Height, Width * 4, GifEncodeOptions.Default, destination, out written, out error),
            ImageFormat.Bmp => ImageCodec.TryEncodeBmp(rgba, Width, Height, Width * 4, BmpEncodeOptions.Default, destination, out written, out error),
            ImageFormat.Tiff => ImageCodec.TryEncodeTiff(rgba, Width, Height, Width * 4, TiffEncodeOptions.Default, destination, out written, out error),
            ImageFormat.Webp => ImageCodec.TryEncodeWebp(rgba, Width, Height, Width * 4, destination, out written, out error),
            ImageFormat.Qoi => ImageCodec.TryEncodeQoi(rgba, Width, Height, Width * 4, destination, out written, out error),
            ImageFormat.Tga => ImageCodec.TryEncodeTga(rgba, Width, Height, Width * 4, TgaEncodeOptions.Default, destination, out written, out error),
            ImageFormat.Pbm => ImageCodec.TryEncodePbm(rgba, Width, Height, Width * 4, PbmEncodeOptions.Default, destination, out written, out error),
            _ => throw new ArgumentOutOfRangeException(nameof(format)),
        };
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

        var maxSize = ImageCodec.GetMaxEncodedSize(Width, Height, format);
        var buffer = new byte[maxSize];
        Assert.True(TryEncode(rgba, format, buffer, out var written, out var error), error.ToString());
        return buffer.AsSpan(0, written).ToArray();
    }
}
