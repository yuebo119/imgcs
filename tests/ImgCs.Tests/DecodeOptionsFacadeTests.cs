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

    [Theory]
    [MemberData(nameof(Formats))]
    public void TryDecodeInto_DefaultOptions_MatchesLegacy(ImageFormat format)
    {
        var encoded = Encode(format);
        var legacy = new byte[Width * Height * 4];
        var withOptions = new byte[legacy.Length];
        Assert.True(ImageCodec.TryDecodeInto(encoded, legacy, Width * 4, out var legacyInfo, out var legacyError), legacyError.ToString());
        Assert.True(ImageCodec.TryDecodeInto(encoded, withOptions, Width * 4, out var optionInfo, out var optionError, DecodeOptions.Default), optionError.ToString());
        Assert.Equal(legacyInfo, optionInfo);
        Assert.Equal(legacy, withOptions);
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public void TryDecodeInto_StrictDimensionLimit_RejectsBeforeDecode(ImageFormat format)
    {
        var encoded = Encode(format);
        var options = new DecodeOptions { Limits = new DecodeLimits { MaxEdge = Width - 1 } };
        var destination = new byte[Width * Height * 4];

        Assert.False(ImageCodec.TryDecodeInto(encoded, destination, Width * 4, out _, out var error, options));
        Assert.Equal(DecodeError.DimensionTooLarge, error);
    }

    [Fact]
    public void TryDecodeInto_InputLimit_RejectsBeforeDecode()
    {
        var encoded = Encode(ImageFormat.Png);
        var options = new DecodeOptions { Limits = new DecodeLimits { MaxInputBytes = encoded.Length - 1 } };

        Assert.False(ImageCodec.TryDecodeInto(encoded, new byte[Width * Height * 4], Width * 4, out _, out var error, options));
        Assert.Equal(DecodeError.DimensionTooLarge, error);
    }

    [Fact]
    public void TryDecodeInto_TargetTooSmall_UsesSharedCapacityRule()
    {
        var encoded = Encode(ImageFormat.Png);
        Assert.False(ImageCodec.TryDecodeInto(encoded, new byte[16], Width * 4, out _, out var error, DecodeOptions.Default));
        Assert.Equal(DecodeError.DestinationTooSmall, error);
    }

    [Fact]
    public void TryDecodeInto_NullOptions_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => ImageCodec.TryDecodeInto([], [], 0, out _, out _, null!));
    }

    [Fact]
    public void TryDecodeInto_OptionsNamedArguments_Compile()
    {
        var encoded = Encode(ImageFormat.Qoi);
        var destination = new byte[Width * Height * 4];
        Assert.True(ImageCodec.TryDecodeInto(
            data: encoded,
            destination: destination,
            destinationStride: Width * 4,
            info: out _,
            error: out var error,
            options: DecodeOptions.Default));
        Assert.Equal(DecodeError.None, error);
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
