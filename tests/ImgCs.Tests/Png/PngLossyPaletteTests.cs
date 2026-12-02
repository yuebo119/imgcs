// PNG 有损调色板测试：体积下降、可被本库与参照解码器读回、颜色数受限、透明输入回退。
using ImgCs.TestKit;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Png")]
[Trait("Category", "png")]
public class PngLossyPaletteTests
{
    [Theory]
    [InlineData(32, false)]
    [InlineData(64, false)]
    [InlineData(64, true)]
    [InlineData(256, false)]
    public void LossyPalette_ShrinksAndRoundTrips(int paletteColors, bool dither)
    {
        const int width = 96;
        const int height = 72;
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 83);

        var lossless = EncodePng(rgba, width, height, PngEncodeOptions.Default);
        var lossy = EncodePng(rgba, width, height, new PngEncodeOptions { PaletteColors = paletteColors, Dither = dither });

        Assert.True(lossy.Length < lossless.Length, $"有损 {lossy.Length} 字节未小于无损 {lossless.Length} 字节");

        var decoded = new byte[width * height * 4];
        Assert.True(ImageCodec.TryDecodeInto(lossy, decoded, width * 4, out var info, out var error, DecodeOptions.Default), error.ToString());
        Assert.Equal(width, info.Width);
        Assert.Equal(height, info.Height);

        // 参照解码器必须能读回，且与本库解码一致。
        using var image = Image.Load<Rgba32>(new MemoryStream(lossy));
        var reference = new byte[width * height * 4];
        image.CopyPixelDataTo(reference);
        Assert.Equal(reference, decoded);
    }

    [Fact]
    public void LossyPalette_LimitsColorCount()
    {
        const int width = 64;
        const int height = 48;
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 89);
        var lossy = EncodePng(rgba, width, height, new PngEncodeOptions { PaletteColors = 8 });
        var decoded = new byte[width * height * 4];
        Assert.True(ImageCodec.TryDecodeInto(lossy, decoded, width * 4, out _, out var error, DecodeOptions.Default), error.ToString());

        var colors = new HashSet<int>();
        for (var i = 0; i < width * height; i++)
        {
            colors.Add(decoded[i * 4] << 16 | decoded[i * 4 + 1] << 8 | decoded[i * 4 + 2]);
        }

        Assert.True(colors.Count <= 8, $"颜色数 {colors.Count} 超过 8");
    }

    [Fact]
    public void LossyPalette_TransparentInput_FallsBackToLossless()
    {
        const int width = 32;
        const int height = 32;
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 97);
        for (var i = 0; i < width * height; i += 3) rgba[i * 4 + 3] = 128;

        var lossy = EncodePng(rgba, width, height, new PngEncodeOptions { PaletteColors = 16 });
        var decoded = new byte[width * height * 4];
        Assert.True(ImageCodec.TryDecodeInto(lossy, decoded, width * 4, out var info, out var error, DecodeOptions.Default), error.ToString());
        Assert.True(info.HasAlpha, "透明输入应回退到保留 alpha 的形态");
        for (var i = 0; i < width * height; i += 3) Assert.Equal(128, decoded[i * 4 + 3]);
    }

    [Fact]
    public void LossyPalette_IsDeterministic()
    {
        const int width = 48;
        const int height = 40;
        var rgba = TestCorpus.Build(TestCorpusProfile.MixedPanels, width, height, 101);
        var options = new PngEncodeOptions { PaletteColors = 32, Dither = true };
        Assert.Equal(EncodePng(rgba, width, height, options), EncodePng(rgba, width, height, options));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(257)]
    public void PaletteColorsOutOfRange_BehavesAsDisabled(int paletteColors)
    {
        const int width = 16;
        const int height = 16;
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, width, height, 103);
        var baseline = EncodePng(rgba, width, height, PngEncodeOptions.Default);
        var withOutOfRange = EncodePng(rgba, width, height, new PngEncodeOptions { PaletteColors = paletteColors });
        Assert.Equal(baseline, withOutOfRange);
    }

    private static byte[] EncodePng(byte[] rgba, int width, int height, PngEncodeOptions options)
    {
        var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Png);
        var destination = new byte[bound];
        Assert.True(ImageCodec.TryEncodePng(rgba, width, height, width * 4, options, destination, out var written, out var error), error.ToString());
        return destination.AsSpan(0, written).ToArray();
    }
}
