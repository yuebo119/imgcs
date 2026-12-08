// IR-17（ADR-035）：GIF 调色板大小与抖动。32/64/256 色可解码且体积单调下降；
// 默认 256 与抖动关闭保持既有产物。
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Gif")]
public class GifPaletteOptionsTests
{
    private const int Width = 64;
    private const int Height = 64;

    [Theory]
    [InlineData(32)]
    [InlineData(64)]
    [InlineData(256)]
    public void PaletteColors_DecodesAndKeepsSizeOrder(int colors)
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, Width, Height, 11);
        var smaller = Encode(colors, dither: false, out var smallerWritten);
        var full = Encode(256, dither: false, out var fullWritten);

        Assert.True(ImageCodec.TryDecode(smaller.AsSpan(0, smallerWritten), out var pixels, out var info, out var error), error.ToString());
        Assert.Equal(Width, info.Width);
        Assert.Equal(Height, info.Height);
        Assert.Equal(Width * Height * 4, pixels.Length);
        Assert.True(smallerWritten <= fullWritten, $"{colors} 色产物 {smallerWritten} B 应不大于 256 色 {fullWritten} B");
    }

    [Fact]
    public void DefaultOptions_MatchExplicitDefaults()
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, Width, Height, 11);
        var fromDefault = Encode(GifEncodeOptions.Default, rgba, out var defaultWritten);
        var fromExplicit = Encode(new GifEncodeOptions { PaletteColors = 256, Dither = false }, rgba, out var explicitWritten);
        Assert.Equal(defaultWritten, explicitWritten);
        Assert.True(fromDefault.AsSpan(0, defaultWritten).SequenceEqual(fromExplicit.AsSpan(0, explicitWritten)));
    }

    [Fact]
    public void Dither_DecodesWithSameDimensions()
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, Width, Height, 11);
        var dither = Encode(new GifEncodeOptions { PaletteColors = 64, Dither = true }, rgba, out var written);

        Assert.True(ImageCodec.TryDecode(dither.AsSpan(0, written), out var pixels, out var info, out var error), error.ToString());
        Assert.Equal(Width, info.Width);
        Assert.Equal(Height, info.Height);
        Assert.Equal(Width * Height * 4, pixels.Length);
    }

    [Fact]
    public void TransparentInput_KeepsTransparencyWithReducedPalette()
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, Width, Height, 11);
        for (var i = 3; i < rgba.Length; i += 4) rgba[i] = (byte)(i % 8 == 3 ? 0 : 255);

        var gif = Encode(new GifEncodeOptions { PaletteColors = 64 }, rgba, out var written);
        Assert.True(ImageCodec.TryDecode(gif.AsSpan(0, written), out var pixels, out var info, out var error), error.ToString());
        Assert.True(info.HasAlpha);
        var transparent = 0;
        for (var i = 3; i < pixels.Length; i += 4)
        {
            if (pixels[i] == 0) transparent++;
        }

        Assert.True(transparent > 0, "透明像素应在解码结果中保留");
    }

    private static byte[] Encode(int colors, bool dither, out int written) =>
        Encode(new GifEncodeOptions { PaletteColors = colors, Dither = dither }, TestCorpus.Build(TestCorpusProfile.PhotoLike, Width, Height, 11), out written);

    private static byte[] Encode(GifEncodeOptions options, byte[] rgba, out int written)
    {
        var gif = new byte[ImageCodec.GetMaxEncodedSize(Width, Height, ImageFormat.Gif)];
        Assert.True(ImageCodec.TryEncodeGif(rgba, Width, Height, Width * 4, options, gif, out written, out var error), error.ToString());
        return gif;
    }
}
