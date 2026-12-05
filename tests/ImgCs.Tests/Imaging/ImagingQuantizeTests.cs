// 颜色量化测试：颜色数上限、低色图无损、抖动改变索引、确定性与错误路径。
using ImgCs.Imaging;
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Imaging")]
[Trait("Category", "imaging")]
public class ImagingQuantizeTests
{
    [Theory]
    [InlineData(2)]
    [InlineData(16)]
    [InlineData(256)]
    public void Quantize_RespectsColorLimit(int maxColors)
    {
        const int width = 64;
        const int height = 48;
        var source = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 67);
        Assert.True(ImageOps.Quantize(new ImageView(source, width, height, width * 4), new QuantizeOptions { MaxColors = maxColors }, out var result, out var error), error.ToString());

        Assert.True(result.ColorCount <= maxColors, $"颜色数 {result.ColorCount} 超过上限 {maxColors}");
        Assert.Equal(result.ColorCount * 3, result.Palette.Length);
        Assert.Equal(width * height, result.Indices.Length);
        foreach (var index in result.Indices)
        {
            Assert.True(index < result.ColorCount, $"索引 {index} 超出调色板范围 {result.ColorCount}");
        }
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(60, 30, 15)]
    [InlineData(255, 255, 255)]
    [InlineData(123, 45, 200)]
    public void Quantize_SingleColor_IsExact(byte r, byte g, byte b)
    {
        const int size = 8;
        var source = new byte[size * size * 4];
        for (var i = 0; i < size * size; i++)
        {
            source[i * 4] = r;
            source[i * 4 + 1] = g;
            source[i * 4 + 2] = b;
            source[i * 4 + 3] = 255;
        }

        Assert.True(ImageOps.Quantize(new ImageView(source, size, size, size * 4), new QuantizeOptions { MaxColors = 16 }, out var result, out var error), error.ToString());
        Assert.Equal(1, result.ColorCount);
        Assert.Equal(r, result.Palette[0]);
        Assert.Equal(g, result.Palette[1]);
        Assert.Equal(b, result.Palette[2]);
        for (var i = 0; i < size * size; i++) Assert.Equal(0, result.Indices[i]);
    }

    [Fact]
    public void Quantize_TwoFarApartColors_AreSeparated()
    {
        const int size = 16;
        var source = new byte[size * size * 4];
        for (var i = 0; i < size * size; i++)
        {
            var bright = i % 2 == 0;
            source[i * 4] = bright ? (byte)0 : (byte)200;
            source[i * 4 + 1] = bright ? (byte)0 : (byte)200;
            source[i * 4 + 2] = bright ? (byte)0 : (byte)200;
            source[i * 4 + 3] = 255;
        }

        Assert.True(ImageOps.Quantize(new ImageView(source, size, size, size * 4), new QuantizeOptions { MaxColors = 4 }, out var result, out var error), error.ToString());
        Assert.Equal(2, result.ColorCount);

        var maxError = 0;
        for (var i = 0; i < size * size; i++)
        {
            var p = result.Indices[i] * 3;
            maxError = Math.Max(maxError, Math.Abs(source[i * 4] - result.Palette[p]));
        }

        Assert.True(maxError == 0, $"相距很远的纯灰两色应精确还原，最大误差 {maxError}");
    }

    [Fact]
    public void Quantize_Dither_ProducesDifferentIndices()
    {
        const int width = 48;
        const int height = 32;
        var source = TestCorpus.Build(TestCorpusProfile.Gradient, width, height, 71);

        Assert.True(ImageOps.Quantize(new ImageView(source, width, height, width * 4), new QuantizeOptions { MaxColors = 4 }, out var plain, out var plainError), plainError.ToString());
        Assert.True(ImageOps.Quantize(new ImageView(source, width, height, width * 4), new QuantizeOptions { MaxColors = 4, Dither = true }, out var dithered, out var ditherError), ditherError.ToString());

        Assert.Equal(plain.ColorCount, dithered.ColorCount);
        Assert.NotEqual(plain.Indices, dithered.Indices);
    }

    [Fact]
    public void Quantize_IsDeterministic()
    {
        const int width = 40;
        const int height = 30;
        var source = TestCorpus.Build(TestCorpusProfile.MixedPanels, width, height, 73);
        var options = new QuantizeOptions { MaxColors = 32, Dither = true };
        Assert.True(ImageOps.Quantize(new ImageView(source, width, height, width * 4), options, out var first, out var firstError), firstError.ToString());
        Assert.True(ImageOps.Quantize(new ImageView(source, width, height, width * 4), options, out var second, out var secondError), secondError.ToString());
        Assert.Equal(first.Palette, second.Palette);
        Assert.Equal(first.Indices, second.Indices);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(257)]
    public void InvalidMaxColors_IsInvalidArgument(int maxColors)
    {
        var source = new byte[16 * 16 * 4];
        Assert.False(ImageOps.Quantize(new ImageView(source, 16, 16, 64), new QuantizeOptions { MaxColors = maxColors }, out _, out var error));
        Assert.Equal(ProcessingError.InvalidArgument, error);
    }

    [Fact]
    public void InvalidStride_IsInvalidArgument()
    {
        var source = new byte[16 * 16 * 4];
        Assert.False(ImageOps.Quantize(new ImageView(source, 16, 16, 63), QuantizeOptions.Default, out _, out var error));
        Assert.Equal(ProcessingError.InvalidArgument, error);
    }
}
