// 浮点 TIFF（SampleFormat=IEEEFP、32 位）专用 float API 测试。
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Tiff")]
[Trait("Category", "tiff")]
public class TiffFloatTests
{
    [Theory]
    [InlineData(TiffCompression.None)]
    [InlineData(TiffCompression.Deflate)]
    public void RoundTrip_FloatRgba(TiffCompression compression)
    {
        const int width = 23;
        const int height = 17;
        var rgba = BuildFloatRgba(width, height);

        var bound = ImageCodec.GetMaxEncodedSizeTiffFloat(width, height);
        var encoded = new byte[bound];
        var options = new TiffFloatEncodeOptions { Compression = compression };
        Assert.True(ImageCodec.TryEncodeTiffFloat(rgba, width, height, width * 4, options, encoded, out var written, out var encodeError), encodeError.ToString());

        Assert.True(ImageCodec.TryDecodeTiffFloat(encoded.AsSpan(0, written), out var decoded, out var info, out var decodeError, DecodeOptions.Default), decodeError.ToString());
        Assert.Equal(ImageFormat.Tiff, info.Format);
        Assert.Equal(width, info.Width);
        Assert.Equal(height, info.Height);
        Assert.Equal(32, info.BitsPerChannel);
        Assert.Equal(width * height * 4, decoded.Length);

        for (var i = 0; i < width * height; i++)
        {
            Assert.Equal(rgba[i * 4], decoded[i * 4]);
            Assert.Equal(rgba[i * 4 + 1], decoded[i * 4 + 1]);
            Assert.Equal(rgba[i * 4 + 2], decoded[i * 4 + 2]);
            // 编码端只写 RGB，解码 alpha 缺省 1.0。
            Assert.Equal(1.0f, decoded[i * 4 + 3]);
        }
    }

    [Fact]
    public void ReadInfo_FloatReports32Bits()
    {
        const int width = 16;
        const int height = 8;
        var rgba = BuildFloatRgba(width, height);
        var bound = ImageCodec.GetMaxEncodedSizeTiffFloat(width, height);
        var encoded = new byte[bound];
        Assert.True(ImageCodec.TryEncodeTiffFloat(rgba, width, height, width * 4, TiffFloatEncodeOptions.Default, encoded, out var written, out var encodeError), encodeError.ToString());

        Assert.True(ImageCodec.TryReadInfo(encoded.AsSpan(0, written), out var info, out var readError, DecodeOptions.Default), readError.ToString());
        Assert.Equal(ImageFormat.Tiff, info.Format);
        Assert.Equal(32, info.BitsPerChannel);
        Assert.Equal(width, info.Width);
        Assert.Equal(height, info.Height);
    }

    [Fact]
    public void GenericRgba8Decode_FloatReturnsUnsupportedFeature()
    {
        const int width = 8;
        const int height = 8;
        var rgba = BuildFloatRgba(width, height);
        var bound = ImageCodec.GetMaxEncodedSizeTiffFloat(width, height);
        var encoded = new byte[bound];
        Assert.True(ImageCodec.TryEncodeTiffFloat(rgba, width, height, width * 4, TiffFloatEncodeOptions.Default, encoded, out var written, out var encodeError), encodeError.ToString());

        var destination = new byte[width * height * 4];
        Assert.False(ImageCodec.TryDecodeInto(encoded.AsSpan(0, written), destination, width * 4, out _, out var error, DecodeOptions.Default));
        Assert.Equal(DecodeError.UnsupportedFeature, error);
    }

    [Fact]
    public void Encode_IsDeterministic()
    {
        const int width = 16;
        const int height = 12;
        var rgba = BuildFloatRgba(width, height);
        var bound = ImageCodec.GetMaxEncodedSizeTiffFloat(width, height);
        var first = new byte[bound];
        var second = new byte[bound];
        Assert.True(ImageCodec.TryEncodeTiffFloat(rgba, width, height, width * 4, new TiffFloatEncodeOptions { Compression = TiffCompression.Deflate }, first, out var firstWritten, out var e1), e1.ToString());
        Assert.True(ImageCodec.TryEncodeTiffFloat(rgba, width, height, width * 4, new TiffFloatEncodeOptions { Compression = TiffCompression.Deflate }, second, out var secondWritten, out var e2), e2.ToString());
        Assert.Equal(firstWritten, secondWritten);
        Assert.Equal(first.AsSpan(0, firstWritten).ToArray(), second.AsSpan(0, secondWritten).ToArray());
    }

    [Fact]
    public void InsufficientBuffer_ReportsRequiredSize()
    {
        const int width = 12;
        const int height = 10;
        var rgba = BuildFloatRgba(width, height);
        var tooSmall = new byte[16];
        Assert.False(ImageCodec.TryEncodeTiffFloat(rgba, width, height, width * 4, TiffFloatEncodeOptions.Default, tooSmall, out var required, out var error));
        Assert.Equal(EncodeError.BufferTooSmall, error);
        Assert.True(required > 16);

        var exact = new byte[required];
        Assert.True(ImageCodec.TryEncodeTiffFloat(rgba, width, height, width * 4, TiffFloatEncodeOptions.Default, exact, out var written, out var okError), okError.ToString());
        Assert.Equal(required, written);
    }

    [Fact]
    public void InvalidStride_IsRejected()
    {
        var rgba = new float[16 * 16 * 4];
        Assert.False(ImageCodec.TryEncodeTiffFloat(rgba, 16, 16, 16 * 4 - 1, TiffFloatEncodeOptions.Default, new byte[4096], out _, out var error));
        Assert.Equal(EncodeError.InvalidArgument, error);
    }

    private static float[] BuildFloatRgba(int width, int height)
    {
        var rgba = new float[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var i = (y * width + x) * 4;
                rgba[i] = x / (float)Math.Max(1, width - 1);
                rgba[i + 1] = y / (float)Math.Max(1, height - 1);
                rgba[i + 2] = ((x + y) & 15) / 8.0f;
                rgba[i + 3] = 1.0f;
            }
        }

        return rgba;
    }
}
