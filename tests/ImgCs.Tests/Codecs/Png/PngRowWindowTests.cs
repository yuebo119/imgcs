// PNG 按需行窗口解码（ADR-018 阶段四）。
// 关键判据：整宽行区间走真按需路径时，结果必须与整图解码的对应行逐字节一致；
// 且窗口外不写出（目标缓冲只按窗口高度分配，越界会直接崩或触发断言）。
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Decode")]
public class PngRowWindowTests
{
    private static byte[] EncodePng(byte[] rgba, int width, int height)
    {
        var png = new byte[ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Png)];
        Assert.True(ImageCodec.TryEncodePng(rgba, width, height, width * 4, PngEncodeOptions.Default, png, out var written, out var error), error.ToString());
        return png.AsSpan(0, written).ToArray();
    }

    [Theory]
    [InlineData(0, 21)]   // 整图
    [InlineData(0, 1)]    // 只有首行
    [InlineData(20, 1)]   // 只有末行
    [InlineData(7, 5)]    // 中间一段
    [InlineData(5, 16)]   // 跨中后段
    public void FullWidthWindow_MatchesFullDecodeRows(int rowStart, int rowCount)
    {
        const int width = 37;
        const int height = 21;
        var source = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 51);
        var png = EncodePng(source, width, height);

        Assert.True(ImageCodec.TryDecode(png, out var full, out var fullInfo, out var e1), e1.ToString());
        Assert.Equal(width, fullInfo.Width);

        var region = new PixelRegion(0, rowStart, width, rowCount);
        var destination = new byte[width * rowCount * 4];
        Assert.True(ImageCodec.TryDecodeRegion(png, region, destination, width * 4, out var info, out var e2), e2.ToString());
        Assert.Equal(width, info.Width);
        Assert.Equal(height, info.Height);

        for (var row = 0; row < rowCount; row++)
        {
            var expected = full.AsSpan((rowStart + row) * width * 4, width * 4);
            var actual = destination.AsSpan(row * width * 4, width * 4);
            Assert.True(expected.SequenceEqual(actual), $"行 {rowStart + row} 不一致");
        }
    }

    [Fact]
    public void FullWidthWindow_WorksAcrossCorpus()
    {
        const int width = 32;
        const int height = 16;
        foreach (var profile in new[]
                 {
                     TestCorpusProfile.WhiteNoise, TestCorpusProfile.Gradient,
                     TestCorpusProfile.UiLowEntropy, TestCorpusProfile.PhotoLike,
                     TestCorpusProfile.TextLike,
                 })
        {
            var source = TestCorpus.Build(profile, width, height, 52);
            var png = EncodePng(source, width, height);

            Assert.True(ImageCodec.TryDecode(png, out var full, out _, out _), profile.ToString());

            var region = new PixelRegion(0, 4, width, 8);
            var destination = new byte[width * 8 * 4];
            Assert.True(ImageCodec.TryDecodeRegion(png, region, destination, width * 4, out _, out var error), $"{profile}: {error}");

            for (var row = 0; row < 8; row++)
            {
                var expected = full.AsSpan((4 + row) * width * 4, width * 4);
                var actual = destination.AsSpan(row * width * 4, width * 4);
                Assert.True(expected.SequenceEqual(actual), $"{profile} 行 {4 + row} 不一致");
            }
        }
    }

    [Fact]
    public void PartialWidthRegion_StillMatchesFullDecode()
    {
        // 非整宽区域不走行窗口（走整图裁剪），结果必须同样正确。
        const int width = 40;
        const int height = 18;
        var source = TestCorpus.Build(TestCorpusProfile.Gradient, width, height, 53);
        var png = EncodePng(source, width, height);

        Assert.True(ImageCodec.TryDecode(png, out var full, out _, out _));

        var region = new PixelRegion(6, 3, 20, 10);
        var destination = new byte[region.Width * region.Height * 4];
        Assert.True(ImageCodec.TryDecodeRegion(png, region, destination, region.Width * 4, out _, out var error), error.ToString());

        for (var row = 0; row < region.Height; row++)
        {
            var expected = full.AsSpan((region.Y + row) * width * 4 + region.X * 4, region.Width * 4);
            var actual = destination.AsSpan(row * region.Width * 4, region.Width * 4);
            Assert.True(expected.SequenceEqual(actual), $"区域行 {row} 不一致");
        }
    }

    [Fact]
    public void OutOfBoundsRegion_ReturnsInvalidData()
    {
        const int width = 16;
        const int height = 16;
        var source = TestCorpus.Build(TestCorpusProfile.Gradient, width, height, 54);
        var png = EncodePng(source, width, height);

        var region = new PixelRegion(0, 10, width, 10); // 10+10 > 16
        var destination = new byte[width * 10 * 4];
        Assert.False(ImageCodec.TryDecodeRegion(png, region, destination, width * 4, out _, out var error));
        Assert.Equal(DecodeError.InvalidData, error);
    }

    [Fact]
    public void InsufficientDestination_ReturnsDestinationTooSmall()
    {
        const int width = 16;
        const int height = 16;
        var source = TestCorpus.Build(TestCorpusProfile.Gradient, width, height, 55);
        var png = EncodePng(source, width, height);

        var region = new PixelRegion(0, 0, width, 8);
        var destination = new byte[width * 4 * 4]; // 只够 4 行
        Assert.False(ImageCodec.TryDecodeRegion(png, region, destination, width * 4, out _, out var error));
        Assert.Equal(DecodeError.DestinationTooSmall, error);
    }

    [Fact]
    public void Adam7Png_FullWidthWindowStillCorrect()
    {
        // 交错 PNG 不走行窗口（fullImage 判定），但结果必须正确。
        const int width = 33;
        const int height = 17;
        var source = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 56);
        using var image = SixLabors.ImageSharp.Image.LoadPixelData<SixLabors.ImageSharp.PixelFormats.Rgba32>(source, width, height);
        using var stream = new MemoryStream();
        image.Save(stream, new SixLabors.ImageSharp.Formats.Png.PngEncoder
        {
            InterlaceMethod = SixLabors.ImageSharp.Formats.Png.PngInterlaceMode.Adam7,
        });
        var png = stream.ToArray();

        Assert.True(ImageCodec.TryDecode(png, out var full, out var fullInfo, out _));
        Assert.True(fullInfo.IsInterlaced);

        var region = new PixelRegion(0, 5, width, 6);
        var destination = new byte[width * 6 * 4];
        Assert.True(ImageCodec.TryDecodeRegion(png, region, destination, width * 4, out _, out var error), error.ToString());

        for (var row = 0; row < 6; row++)
        {
            var expected = full.AsSpan((5 + row) * width * 4, width * 4);
            var actual = destination.AsSpan(row * width * 4, width * 4);
            Assert.True(expected.SequenceEqual(actual), $"adam7 行 {5 + row} 不一致");
        }
    }
}
