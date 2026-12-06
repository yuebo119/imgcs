using System.Text;
using TinyEXR;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Exr")]
[Trait("Category", "exr")]
public class ExrTests
{
    private const int Width = 8;
    private const int Height = 6;

    [Theory]
    [InlineData(ExrCompression.None)]
    [InlineData(ExrCompression.Rle)]
    [InlineData(ExrCompression.Zips)]
    [InlineData(ExrCompression.Zip)]
    public void Half_RoundTrips(ExrCompression compression)
    {
        var source = BuildSource();
        var encoded = Encode(source, ExrPixelType.Half, compression);

        Assert.True(ImageCodec.TryDecodeFloat(encoded, out var decoded, out var info, out var error), error.ToString());
        Assert.Equal(ImageFormat.Exr, info.Format);
        Assert.Equal(Width, info.Width);
        Assert.Equal(Height, info.Height);
        Assert.Equal(16, info.BitsPerChannel);
        Assert.True(info.HasAlpha);

        for (var i = 0; i < source.Length; i++)
        {
            Assert.Equal(RoundToHalf(source[i]), decoded[i]);
        }
    }

    [Theory]
    [InlineData(ExrCompression.None)]
    [InlineData(ExrCompression.Rle)]
    [InlineData(ExrCompression.Zips)]
    [InlineData(ExrCompression.Zip)]
    public void Float_RoundTrips(ExrCompression compression)
    {
        var source = BuildSource();
        var encoded = Encode(source, ExrPixelType.Float, compression);

        Assert.True(ImageCodec.TryDecodeFloat(encoded, out var decoded, out var info, out var error), error.ToString());
        Assert.Equal(32, info.BitsPerChannel);
        Assert.Equal(source, decoded);
    }

    [Theory]
    [InlineData(ExrCompression.None)]
    [InlineData(ExrCompression.Rle)]
    [InlineData(ExrCompression.Zips)]
    [InlineData(ExrCompression.Zip)]
    public void OurEncode_IsReadableByOracle(ExrCompression compression)
    {
        var source = BuildSource();
        var encoded = Encode(source, ExrPixelType.Float, compression);

        var result = Exr.LoadEXRFromMemory(encoded, out var decoded, out var width, out var height);
        Assert.Equal(ExrResult.Success, result);
        Assert.Equal(Width, width);
        Assert.Equal(Height, height);
        Assert.Equal(source, decoded);
    }

    [Fact]
    public void OracleEncode_IsReadableByUs()
    {
        var source = BuildSource();
        var save = Exr.SaveEXRToMemory(source, Width, Height, 4, false, out var encoded);
        Assert.Equal(ExrResult.Success, save);

        Assert.True(ImageCodec.TryDecodeFloat(encoded, out var decoded, out var info, out var error), error.ToString());
        Assert.Equal(ImageFormat.Exr, info.Format);
        Assert.Equal(Width, info.Width);
        Assert.Equal(Height, info.Height);
        Assert.Equal(source, decoded);
    }

    [Fact]
    public void GenericRgba8Decode_ReturnsUnsupported()
    {
        var encoded = Encode(BuildSource(), ExrPixelType.Half, ExrCompression.Zips);
        Assert.False(ImageCodec.TryDecode(encoded, out _, out _, out var error));
        Assert.Equal(DecodeError.UnsupportedFeature, error);
    }

    [Fact]
    public void TryReadInfo_WorksWithoutPixelDecode()
    {
        var encoded = Encode(BuildSource(), ExrPixelType.Half, ExrCompression.Zip);
        Assert.True(ImageCodec.TryReadInfo(encoded, out var info, out var error, DecodeOptions.Default), error.ToString());
        Assert.Equal(ImageFormat.Exr, info.Format);
        Assert.Equal(Width, info.Width);
        Assert.Equal(Height, info.Height);
        Assert.Equal(16, info.BitsPerChannel);
    }

    [Fact]
    public void TruncatedInput_FailsWithoutThrowing()
    {
        var encoded = Encode(BuildSource(), ExrPixelType.Float, ExrCompression.Zip);
        foreach (var cut in new[] { 8, encoded.Length / 2, encoded.Length - 1 })
        {
            Assert.False(ImageCodec.TryDecodeFloat(encoded.AsSpan(0, cut), out _, out _, out var error));
            Assert.NotEqual(DecodeError.None, error);
        }
    }

    [Fact]
    public void TiledFlagWithoutTilesAttribute_IsInvalid()
    {
        // 只有 version 的 tiled 标志、没有 tiles 属性属结构非法；完整 tiled 流见 ExrTiledTests。
        var encoded = Encode(BuildSource(), ExrPixelType.Half, ExrCompression.Zips);
        encoded[5] |= 0x02; // version flag 0x200
        Assert.False(ImageCodec.TryDecodeFloat(encoded, out _, out _, out var error));
        Assert.Equal(DecodeError.InvalidData, error);
    }

    [Fact]
    public void PizCompression_IsUnsupported()
    {
        var encoded = Encode(BuildSource(), ExrPixelType.Half, ExrCompression.Zips);
        var marker = Encoding.ASCII.GetBytes("compression\0compression\0");
        var index = encoded.AsSpan().IndexOf(marker);
        Assert.True(index > 0);
        var valueOffset = index + marker.Length + 4;
        encoded[valueOffset] = 4;
        Assert.False(ImageCodec.TryDecodeFloat(encoded, out _, out _, out var error));
        Assert.Equal(DecodeError.UnsupportedFeature, error);
    }

    [Fact]
    public void Encode_IsDeterministic()
    {
        var source = BuildSource();
        var first = Encode(source, ExrPixelType.Float, ExrCompression.Zip);
        var second = Encode(source, ExrPixelType.Float, ExrCompression.Zip);
        Assert.Equal(first, second);
    }

    [Fact]
    public void MaxEncodedSize_IsExactEnough()
    {
        var source = BuildSource();
        var bound = ImageCodec.GetMaxEncodedSize(Width, Height, ImageFormat.Exr);
        Assert.True(bound > 0);

        var product = new byte[bound];
        Assert.True(ImageCodec.TryEncodeFloat(source, Width, Height, Width * 4, new ExrEncodeOptions { PixelType = ExrPixelType.Float, Compression = ExrCompression.Zip }, product, out var written, out var error), error.ToString());
        Assert.InRange(written, 1, bound);

        var tooSmall = new byte[written - 1];
        Assert.False(ImageCodec.TryEncodeFloat(source, Width, Height, Width * 4, new ExrEncodeOptions { PixelType = ExrPixelType.Float, Compression = ExrCompression.Zip }, tooSmall, out var required, out var smallError));
        Assert.Equal(EncodeError.DestinationTooSmall, smallError);
        Assert.True(required >= written);
    }

    [Fact]
    public void AttributeSizeNearIntMax_ReturnsTruncatedWithoutException()
    {
        // P0-A11：position + size 的 int 加法在 size 接近 int.MaxValue 时回绕为负，
        // 长度检查被绕过，随后负数索引抛异常。
        var exr = new byte[]
        {
            0x76, 0x2F, 0x31, 0x01, 0x02, 0x00, 0x00, 0x00, // magic + version
            (byte)'c', (byte)'h', (byte)'a', (byte)'n', (byte)'n', (byte)'e', (byte)'l', (byte)'s', 0,
            (byte)'c', (byte)'h', (byte)'l', (byte)'i', (byte)'s', (byte)'t', 0,
            0xFF, 0xFF, 0xFF, 0x7F, // size = int.MaxValue
        };
        var destination = new float[4];

        Assert.False(ImageCodec.TryDecodeFloatInto(exr, destination, 8, out _, out var error), "属性 size=int.MaxValue 必须失败");
        Assert.Equal(DecodeError.Truncated, error);
    }

    [Fact]
    public void AttributeSizeNearIntMax_ReturnsTruncatedWithoutException_DecodeFloat()
    {
        var exr = new byte[]
        {
            0x76, 0x2F, 0x31, 0x01, 0x02, 0x00, 0x00, 0x00,
            (byte)'c', (byte)'h', (byte)'a', (byte)'n', (byte)'n', (byte)'e', (byte)'l', (byte)'s', 0,
            (byte)'c', (byte)'h', (byte)'l', (byte)'i', (byte)'s', (byte)'t', 0,
            0xFF, 0xFF, 0xFF, 0x7F,
        };

        Assert.False(ImageCodec.TryDecodeFloat(exr, out _, out _, out var error));
        Assert.Equal(DecodeError.Truncated, error);
    }

    [Fact]
    public void DecodeFloatInto_MatchesAllocated()
    {
        var source = BuildSource();
        var encoded = Encode(source, ExrPixelType.Float, ExrCompression.Zip);

        Assert.True(ImageCodec.TryDecodeFloat(encoded, out var expected, out var expectedInfo, out var e1), e1.ToString());

        var destination = new float[Width * Height * 4];
        Assert.True(ImageCodec.TryDecodeFloatInto(encoded, destination, Width * 4, out var info, out var e2), e2.ToString());
        Assert.Equal(expectedInfo, info);
        Assert.Equal(expected, destination);
    }

    private static byte[] Encode(float[] source, ExrPixelType pixelType, ExrCompression compression)
    {
        var bound = ImageCodec.GetMaxEncodedSize(Width, Height, ImageFormat.Exr);
        var product = new byte[bound];
        Assert.True(ImageCodec.TryEncodeFloat(
            source, Width, Height, Width * 4,
            new ExrEncodeOptions { PixelType = pixelType, Compression = compression },
            product, out var written, out var error), error.ToString());
        return product.AsSpan(0, written).ToArray();
    }

    private static float[] BuildSource()
    {
        var rgba = new float[Width * Height * 4];
        for (var i = 0; i < Width * Height; i++)
        {
            rgba[i * 4] = (i % 16) * 0.25f - 1f;
            rgba[i * 4 + 1] = (i % 8) * 0.5f;
            rgba[i * 4 + 2] = (i % 4) * 0.125f;
            rgba[i * 4 + 3] = 1f;
        }

        return rgba;
    }

    private static float RoundToHalf(float value) =>
        (float)BitConverter.Int16BitsToHalf(BitConverter.HalfToInt16Bits((Half)value));
}
