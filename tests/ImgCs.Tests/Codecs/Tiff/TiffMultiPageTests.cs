// TIFF 多页（ADR-019）：页数读取、按页解码、与单页入口的行为边界。
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Tiff")]
public class TiffMultiPageTests
{
    private static byte[] BuildRgb(int width, int height, byte r, byte g, byte b)
    {
        var rgb = new byte[width * height * 3];
        for (var i = 0; i < width * height; i++)
        {
            rgb[i * 3] = r;
            rgb[i * 3 + 1] = g;
            rgb[i * 3 + 2] = b;
        }

        return rgb;
    }

    [Fact]
    public void PageCount_ReportsThreePages()
    {
        const int width = 6;
        const int height = 4;
        var tiff = MultiPageTiffWriter.Write(
        [
            (BuildRgb(width, height, 255, 0, 0), width, height),
            (BuildRgb(width, height, 0, 255, 0), width, height),
            (BuildRgb(width, height, 0, 0, 255), width, height),
        ]);

        Assert.True(ImageCodec.TryReadPageCount(tiff, out var count, out var error), error.ToString());
        Assert.Equal(3, count);
    }

    [Fact]
    public void SinglePage_ReportsOnePage()
    {
        const int width = 5;
        const int height = 3;
        var tiff = MultiPageTiffWriter.Write([(BuildRgb(width, height, 10, 20, 30), width, height)]);

        Assert.True(ImageCodec.TryReadPageCount(tiff, out var count, out _));
        Assert.Equal(1, count);
    }

    [Fact]
    public void ReadPageInfo_ReportsPerPageDimensions()
    {
        // S-3：异尺寸多页，逐页读头拿到各自尺寸（两段式分配依据）。
        var tiff = MultiPageTiffWriter.Write(
        [
            (BuildRgb(6, 4, 255, 0, 0), 6, 4),
            (BuildRgb(3, 9, 0, 255, 0), 3, 9),
        ]);

        Assert.True(ImageCodec.TryReadPageInfo(tiff, 0, out var first, out var e1), e1.ToString());
        Assert.Equal(6, first.Width);
        Assert.Equal(4, first.Height);

        Assert.True(ImageCodec.TryReadPageInfo(tiff, 1, out var second, out var e2), e2.ToString());
        Assert.Equal(3, second.Width);
        Assert.Equal(9, second.Height);

        Assert.False(ImageCodec.TryReadPageInfo(tiff, 2, out _, out var e3));
        Assert.Equal(DecodeError.InvalidData, e3);
    }

    [Fact]
    public void DecodePage_ReturnsEachPagePixels()
    {
        const int width = 5;
        const int height = 3;
        var first = BuildRgb(width, height, 255, 0, 0);
        var second = BuildRgb(width, height, 0, 255, 0);
        var tiff = MultiPageTiffWriter.Write([(first, width, height), (second, width, height)]);

        var page0 = new byte[width * height * 4];
        Assert.True(ImageCodec.TryDecodePage(tiff, 0, page0, width * 4, out var info0, out var e0), e0.ToString());
        Assert.Equal(width, info0.Width);
        Assert.Equal(height, info0.Height);

        var page1 = new byte[width * height * 4];
        Assert.True(ImageCodec.TryDecodePage(tiff, 1, page1, width * 4, out _, out var e1), e1.ToString());

        // 第 0 页全红
        for (var i = 0; i < width * height; i++)
        {
            Assert.Equal(255, page0[i * 4]);
            Assert.Equal(0, page0[i * 4 + 1]);
            Assert.Equal(255, page0[i * 4 + 3]);
        }

        // 第 1 页全绿
        for (var i = 0; i < width * height; i++)
        {
            Assert.Equal(0, page1[i * 4]);
            Assert.Equal(255, page1[i * 4 + 1]);
            Assert.Equal(255, page1[i * 4 + 3]);
        }
    }

    [Fact]
    public void PageIndexOutOfRange_ReturnsInvalidData()
    {
        const int width = 4;
        const int height = 4;
        var tiff = MultiPageTiffWriter.Write([(BuildRgb(width, height, 1, 2, 3), width, height)]);

        var destination = new byte[width * height * 4];
        Assert.False(ImageCodec.TryDecodePage(tiff, 3, destination, width * 4, out _, out var error));
        Assert.Equal(DecodeError.InvalidData, error);
    }

    [Fact]
    public void NegativePageIndex_ReturnsInvalidData()
    {
        var tiff = MultiPageTiffWriter.Write([(BuildRgb(2, 2, 1, 2, 3), 2, 2)]);
        var destination = new byte[2 * 2 * 4];
        Assert.False(ImageCodec.TryDecodePage(tiff, -1, destination, 8, out _, out var error));
        Assert.Equal(DecodeError.InvalidData, error);
    }

    [Fact]
    public void NonTiff_PageCountReturnsOne_DecodePageUnsupported()
    {
        var png = new byte[ImageCodec.GetMaxEncodedSize(4, 4, ImageFormat.Png)];
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, 4, 4, 81);
        Assert.True(ImageCodec.TryEncodePng(rgba, 4, 4, 16, PngEncodeOptions.Default, png, out var written, out _));

        // 查询类入口降级：单页格式返回 1 页成功（ADR-024）。
        Assert.True(ImageCodec.TryReadPageCount(png.AsSpan(0, written), out var count, out var error), error.ToString());
        Assert.Equal(1, count);

        var destination = new byte[4 * 4 * 4];
        Assert.False(ImageCodec.TryDecodePage(png.AsSpan(0, written), 0, destination, 16, out _, out var error2));
        Assert.Equal(DecodeError.UnsupportedFeature, error2);
    }

    [Fact]
    public void ExistingSinglePageEntry_StillRejectsMultiPage()
    {
        // 回归：既有 TryDecode 对多页必须仍返回 UnsupportedFeature，不能静默只解第 0 页。
        const int width = 4;
        const int height = 4;
        var tiff = MultiPageTiffWriter.Write(
        [
            (BuildRgb(width, height, 255, 0, 0), width, height),
            (BuildRgb(width, height, 0, 0, 255), width, height),
        ]);

        Assert.False(ImageCodec.TryDecode(tiff, out _, out _, out var error));
        Assert.Equal(DecodeError.UnsupportedFeature, error);
    }

    [Fact]
    public void SinglePageDecode_MatchesExistingEntry()
    {
        // 单页 TIFF：多页入口的第 0 页与既有入口逐字节一致。
        const int width = 7;
        const int height = 5;
        var tiff = MultiPageTiffWriter.Write([(BuildRgb(width, height, 40, 80, 120), width, height)]);

        Assert.True(ImageCodec.TryDecode(tiff, out var expected, out _, out var e1), e1.ToString());

        var actual = new byte[width * height * 4];
        Assert.True(ImageCodec.TryDecodePage(tiff, 0, actual, width * 4, out _, out var e2), e2.ToString());

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void DestinationTooSmall_ReturnsError()
    {
        const int width = 6;
        const int height = 4;
        var tiff = MultiPageTiffWriter.Write([(BuildRgb(width, height, 1, 2, 3), width, height)]);

        var destination = new byte[width * 2 * 4]; // 只够 2 行
        Assert.False(ImageCodec.TryDecodePage(tiff, 0, destination, width * 4, out _, out var error));
        Assert.Equal(DecodeError.DestinationTooSmall, error);
    }

    [Fact]
    public void ApplyOrientation_StillWritesPixels()
    {
        // 回归：TIFF 的 Orientation 恒为 1，ApplyOrientation=true 对多页入口应是 no-op，
        // 但目标缓冲必须照常写入（曾因走分配后转换分支返回 true 却一个字节都没写）。
        const int width = 3;
        const int height = 2;
        var tiff = MultiPageTiffWriter.Write([(BuildRgb(width, height, 7, 8, 9), width, height)]);
        var destination = new byte[width * height * 4];
        var options = new DecodeOptions { ApplyOrientation = true };

        Assert.True(ImageCodec.TryDecodePage(tiff, 0, destination, width * 4, out var info, out var error, options), error.ToString());
        Assert.Equal(width, info.Width);
        Assert.Equal(height, info.Height);

        for (var i = 0; i < width * height; i++)
        {
            Assert.Equal(7, destination[i * 4]);
            Assert.Equal(8, destination[i * 4 + 1]);
            Assert.Equal(9, destination[i * 4 + 2]);
            Assert.Equal(255, destination[i * 4 + 3]);
        }
    }
}
