// 编码选项校验的二分规则（任务 O-13）：
// 结构性非法（取值域错误）在 init 校验时抛；环境性失败在编码入口返回错误码。
// PngEncodeOptions.PaletteColors 与 WebpLossyEncodeOptions.Quality 采用 init 校验；
// JpegEncodeOptions.Quality 与 TiffEncodeOptions.TileWidth 登记为例外（编码入口返回错误码）。
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Core")]
public class EncodeOptionValidationTests
{
    private static readonly byte[] Rgba = new byte[4 * 4 * 4];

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

    // 例外：JpegEncodeOptions.Quality 由编码入口返回错误码，不在 init 抛。
    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    public void JpegQuality_OutOfRange_ReturnsInvalidArgument(int value)
    {
        var dest = new byte[4096];
        Assert.False(ImageCodec.TryEncodeJpeg(Rgba, 4, 4, 16, new JpegEncodeOptions { Quality = value }, dest, out _, out var error));
        Assert.Equal(EncodeError.InvalidArgument, error);
    }

    // 例外：TiffEncodeOptions.TileWidth 由编码入口返回错误码，不在 init 抛。
    [Theory]
    [InlineData(15)]
    [InlineData(272)]
    public void TiffTileWidth_OutOfRange_ReturnsInvalidArgument(int value)
    {
        var dest = new byte[4096];
        Assert.False(ImageCodec.TryEncodeTiff(Rgba, 4, 4, 16, new TiffEncodeOptions { Tiling = true, TileWidth = value }, dest, out _, out var error));
        Assert.Equal(EncodeError.InvalidArgument, error);
    }
}
