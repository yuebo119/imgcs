// 编码选项校验的二分规则（任务 O-13 / ADR-022）：
// 结构性非法（取值域错误）在 init 校验时抛；环境性失败在编码入口返回错误码。
// 四类结构性选项（Png PaletteColors、Webp 与 Jpeg 的 Quality、Tiff TileWidth）统一采用 init 校验，
// 不再保留「编码入口返回错误码」的例外。
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Core")]
public class EncodeOptionValidationTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(257)]
    [InlineData(-1)]
    public void PngPaletteColors_OutOfRange_ThrowsOnInit(int value)
        => Assert.Throws<ArgumentOutOfRangeException>(() => new PngEncodeOptions { PaletteColors = value });

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(256)]
    public void PngPaletteColors_Valid_Accepted(int value)
    {
        var options = new PngEncodeOptions { PaletteColors = value };
        Assert.Equal(value, options.PaletteColors);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(101)]
    public void WebpLossyQuality_OutOfRange_ThrowsOnInit(int value)
        => Assert.Throws<ArgumentOutOfRangeException>(() => new WebpLossyEncodeOptions { Quality = value });

    [Theory]
    [InlineData(0)]
    [InlineData(75)]
    [InlineData(100)]
    public void WebpLossyQuality_Valid_Accepted(int value)
    {
        var options = new WebpLossyEncodeOptions { Quality = value };
        Assert.Equal(value, options.Quality);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    public void JpegQuality_OutOfRange_ThrowsOnInit(int value)
        => Assert.Throws<ArgumentOutOfRangeException>(() => new JpegEncodeOptions { Quality = value });

    [Theory]
    [InlineData(1)]
    [InlineData(85)]
    [InlineData(100)]
    public void JpegQuality_Valid_Accepted(int value)
    {
        var options = new JpegEncodeOptions { Quality = value };
        Assert.Equal(value, options.Quality);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(15)]
    [InlineData(24)]
    [InlineData(272)]
    public void TiffTileWidth_OutOfRange_ThrowsOnInit(int value)
        => Assert.Throws<ArgumentOutOfRangeException>(() => new TiffEncodeOptions { TileWidth = value });

    [Theory]
    [InlineData(16)]
    [InlineData(64)]
    [InlineData(256)]
    public void TiffTileWidth_Valid_Accepted(int value)
    {
        var options = new TiffEncodeOptions { TileWidth = value };
        Assert.Equal(value, options.TileWidth);
    }
}
