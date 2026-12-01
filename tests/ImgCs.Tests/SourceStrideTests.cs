using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Facade")]
public class SourceStrideTests
{
    [Fact]
    public void Qoi_PaddedStride_EncodesLogicalPixels()
    {
        var source = new byte[12 * 2];
        WritePixel(source, 0, 0, 12, 255, 0, 0, 255);
        WritePixel(source, 1, 0, 12, 0, 255, 0, 255);
        WritePixel(source, 0, 1, 12, 0, 0, 255, 255);
        WritePixel(source, 1, 1, 12, 255, 255, 255, 255);
        var encoded = Encode(ImageFormat.Qoi, source, 12);
        var decoded = new byte[16];

        Assert.True(ImageCodec.TryDecodeInto(encoded, decoded, 8, out _, out var error, DecodeOptions.Default), error.ToString());
        Assert.Equal(new byte[] { 255, 0, 0, 255, 0, 255, 0, 255, 0, 0, 255, 255, 255, 255, 255, 255 }, decoded);
    }

    [Fact]
    public void Gif_PaddedStride_DoesNotTreatPaddingAsTransparency()
    {
        var padded = new byte[12 * 2];
        WritePixel(padded, 0, 0, 12, 255, 0, 0, 255);
        WritePixel(padded, 1, 0, 12, 0, 255, 0, 255);
        WritePixel(padded, 0, 1, 12, 0, 0, 255, 255);
        WritePixel(padded, 1, 1, 12, 255, 255, 255, 255);
        var tight = new byte[16];
        padded.AsSpan(0, 8).CopyTo(tight);
        padded.AsSpan(12, 8).CopyTo(tight.AsSpan(8));

        var paddedProduct = Encode(ImageFormat.Gif, padded, 12);
        var tightProduct = Encode(ImageFormat.Gif, tight, 8);
        Assert.Equal(tightProduct, paddedProduct);
    }

    [Fact]
    public void TryEncode_ShortSource_ReturnsInvalidArgument()
    {
        var destination = new byte[ImageCodec.GetMaxEncodedSize(2, 2, ImageFormat.Qoi)];

        var ok = ImageCodec.TryEncodeQoi(new byte[1], 2, 2, 8, destination, out _, out var error);

        Assert.False(ok);
        Assert.Equal(EncodeError.InvalidArgument, error);
    }

    private static byte[] Encode(ImageFormat format, byte[] source, int stride)
    {
        var destination = new byte[ImageCodec.GetMaxEncodedSize(2, 2, format)];
        Assert.True(TryEncode(source, 2, 2, stride, format, destination, out var written, out var error), error.ToString());
        return destination.AsSpan(0, written).ToArray();
    }

    private static bool TryEncode(byte[] source, int width, int height, int stride, ImageFormat format,
        byte[] destination, out int written, out EncodeError error)
    {
        return format switch
        {
            ImageFormat.Jpeg => ImageCodec.TryEncodeJpeg(source, width, height, stride, JpegEncodeOptions.Default, destination, out written, out error),
            ImageFormat.Png => ImageCodec.TryEncodePng(source, width, height, stride, PngEncodeOptions.Default, destination, out written, out error),
            ImageFormat.Gif => ImageCodec.TryEncodeGif(source, width, height, stride, GifEncodeOptions.Default, destination, out written, out error),
            ImageFormat.Bmp => ImageCodec.TryEncodeBmp(source, width, height, stride, BmpEncodeOptions.Default, destination, out written, out error),
            ImageFormat.Tiff => ImageCodec.TryEncodeTiff(source, width, height, stride, TiffEncodeOptions.Default, destination, out written, out error),
            ImageFormat.Webp => ImageCodec.TryEncodeWebp(source, width, height, stride, destination, out written, out error),
            ImageFormat.Qoi => ImageCodec.TryEncodeQoi(source, width, height, stride, destination, out written, out error),
            ImageFormat.Tga => ImageCodec.TryEncodeTga(source, width, height, stride, TgaEncodeOptions.Default, destination, out written, out error),
            ImageFormat.Pbm => ImageCodec.TryEncodePbm(source, width, height, stride, PbmEncodeOptions.Default, destination, out written, out error),
            _ => throw new ArgumentOutOfRangeException(nameof(format)),
        };
    }

    private static void WritePixel(byte[] buffer, int x, int y, int stride, byte r, byte g, byte b, byte a)
    {
        var offset = y * stride + x * 4;
        buffer[offset] = r;
        buffer[offset + 1] = g;
        buffer[offset + 2] = b;
        buffer[offset + 3] = a;
    }
}
