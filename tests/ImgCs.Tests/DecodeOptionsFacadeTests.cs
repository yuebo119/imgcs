using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Facade")]
public class DecodeOptionsFacadeTests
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
    public void TryReadInfo_DefaultOptions_MatchesLegacy(ImageFormat format)
    {
        var encoded = Encode(format);
        Assert.True(ImageCodec.TryReadInfo(encoded, out var legacyInfo, out var legacyError), legacyError.ToString());
        Assert.True(ImageCodec.TryReadInfo(encoded, out var optionInfo, out var optionError, DecodeOptions.Default), optionError.ToString());
        Assert.Equal(legacyInfo, optionInfo);
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public void TryReadInfo_StrictDimensionLimit_RejectsAfterHeaderParse(ImageFormat format)
    {
        var encoded = Encode(format);
        var options = new DecodeOptions { Limits = new DecodeLimits { MaxEdge = Width - 1 } };

        Assert.False(ImageCodec.TryReadInfo(encoded, out var info, out var error, options));
        Assert.Equal(DecodeError.DimensionTooLarge, error);
        Assert.Equal(default, info);
    }

    [Fact]
    public void TryReadInfo_InputLimit_RejectsBeforeParsing()
    {
        var encoded = Encode(ImageFormat.Png);
        var options = new DecodeOptions { Limits = new DecodeLimits { MaxInputBytes = encoded.Length - 1 } };

        Assert.False(ImageCodec.TryReadInfo(encoded, out var info, out var error, options));
        Assert.Equal(DecodeError.DimensionTooLarge, error);
        Assert.Equal(default, info);
    }

    [Fact]
    public void TryReadInfo_NullOptions_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => ImageCodec.TryReadInfo([], out _, out _, null!));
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

        var buffer = new byte[ImageCodec.GetMaxEncodedSize(Width, Height, format, null)];
        Assert.True(ImageCodec.TryEncode(rgba, Width, Height, Width * 4, format, null, buffer, out var written, out var error), error.ToString());
        return buffer.AsSpan(0, written).ToArray();
    }
}
