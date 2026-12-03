// 区域解码测试：子区域与整图解码对应区逐字节一致，布局、边界与容量校验。
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Decode")]
[Trait("Category", "decode")]
public class DecodeRegionTests
{
    [Theory]
    [InlineData(4, 0)]
    [InlineData(3, 2)]
    public void Region_MatchesFullDecodeSubRect(int bytesPerPixel, int pixelFormatValue)
    {
        const int width = 37;
        const int height = 21;
        var format = (PixelFormat)pixelFormatValue;
        var source = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 43);
        var png = EncodePng(source, width, height);

        var options = new DecodeOptions { PixelFormat = format };
        Assert.True(ImageCodec.TryDecode(png, out var full, out var fullInfo, out var fullError, options), fullError.ToString());
        Assert.Equal(width * height * bytesPerPixel, full.Length);

        var region = new PixelRegion(5, 3, 20, 9);
        var destination = new byte[region.Width * region.Height * bytesPerPixel];
        Assert.True(ImageCodec.TryDecodeRegion(png, region, destination, region.Width * bytesPerPixel, out var info, out var error, options), error.ToString());
        Assert.Equal(fullInfo, info);

        var fullStride = width * bytesPerPixel;
        var copyBytes = region.Width * bytesPerPixel;
        for (var row = 0; row < region.Height; row++)
        {
            var expected = full.AsSpan((region.Y + row) * fullStride + region.X * bytesPerPixel, copyBytes);
            var actual = destination.AsSpan(row * region.Width * bytesPerPixel, copyBytes);
            Assert.True(expected.SequenceEqual(actual), $"区域行 {row} 不一致");
        }
    }

    [Fact]
    public void FullRegion_EqualsFullDecode()
    {
        const int width = 23;
        const int height = 17;
        var source = TestCorpus.Build(TestCorpusProfile.Gradient, width, height, 47);
        var png = EncodePng(source, width, height);

        Assert.True(ImageCodec.TryDecode(png, out var full, out _, out var fullError), fullError.ToString());
        var destination = new byte[width * height * 4];
        Assert.True(ImageCodec.TryDecodeRegion(png, new PixelRegion(0, 0, width, height), destination, width * 4, out _, out var error), error.ToString());
        Assert.Equal(full, destination);
    }

    [Theory]
    [InlineData(-1, 0, 4, 4)]
    [InlineData(0, -1, 4, 4)]
    [InlineData(0, 0, 0, 4)]
    [InlineData(0, 0, 4, 0)]
    public void InvalidRegion_IsInvalidData(int x, int y, int regionWidth, int regionHeight)
    {
        const int width = 16;
        const int height = 16;
        var source = TestCorpus.Build(TestCorpusProfile.Gradient, width, height, 53);
        var png = EncodePng(source, width, height);
        var destination = new byte[64];
        Assert.False(ImageCodec.TryDecodeRegion(png, new PixelRegion(x, y, regionWidth, regionHeight), destination, regionWidth * 4, out _, out var error));
        Assert.Equal(DecodeError.InvalidData, error);
    }

    [Fact]
    public void RegionBeyondBounds_IsInvalidData()
    {
        const int width = 16;
        const int height = 16;
        var source = TestCorpus.Build(TestCorpusProfile.Gradient, width, height, 59);
        var png = EncodePng(source, width, height);
        var destination = new byte[32 * 32 * 4];
        Assert.False(ImageCodec.TryDecodeRegion(png, new PixelRegion(8, 8, 10, 10), destination, 10 * 4, out _, out var error));
        Assert.Equal(DecodeError.InvalidData, error);
    }

    [Fact]
    public void DestinationTooSmall_IsReported()
    {
        const int width = 16;
        const int height = 16;
        var source = TestCorpus.Build(TestCorpusProfile.Gradient, width, height, 61);
        var png = EncodePng(source, width, height);
        var region = new PixelRegion(2, 2, 8, 8);

        Assert.False(ImageCodec.TryDecodeRegion(png, region, new byte[8 * 8 * 4], 8 * 4 - 1, out _, out var error));
        Assert.Equal(DecodeError.DestinationTooSmall, error);

        Assert.False(ImageCodec.TryDecodeRegion(png, region, new byte[8 * 8 * 4 - 1], 8 * 4, out _, out error));
        Assert.Equal(DecodeError.DestinationTooSmall, error);
    }

    [Fact]
    public void ScaleDenomWithRegion_MatchesScaledFullDecode()
    {
        // P0-C04：输出坐标系必须应用 ScaleDenom。区域坐标按缩放后坐标系解释，
        // 与整图缩放解码的同区域逐像素一致（原实现按源尺寸校验与裁剪）。
        var jpeg = JpegFixtures.Encode(64, 48, quality: 90);
        var options = new DecodeOptions { ScaleDenom = 2 };

        Assert.True(ImageCodec.TryReadInfo(jpeg, out var info, out var infoError, options), infoError.ToString());
        // TryReadInfo 在 ScaleDenom 生效时返回输出坐标系尺寸（JpegCodec 的 InfoOnly 分支）。
        var outputWidth = info.Width;
        var outputHeight = info.Height;
        Assert.Equal(32, outputWidth);
        Assert.Equal(24, outputHeight);
        var full = new byte[outputWidth * outputHeight * 4];
        Assert.True(ImageCodec.TryDecodeInto(jpeg, full, outputWidth * 4, out var fullInfo, out var fullError, options), fullError.ToString());
        Assert.Equal(outputWidth, fullInfo.Width);

        var region = new PixelRegion(4, 3, 8, 6);
        var cropped = new byte[region.Width * region.Height * 4];
        Assert.True(ImageCodec.TryDecodeRegion(jpeg, region, cropped, region.Width * 4, out _, out var regionError, options), regionError.ToString());

        for (var row = 0; row < region.Height; row++)
        {
            var expected = full.AsSpan(((region.Y + row) * outputWidth + region.X) * 4, region.Width * 4);
            var actual = cropped.AsSpan(row * region.Width * 4, region.Width * 4);
            Assert.True(expected.SequenceEqual(actual), $"缩放区域行 {row} 不一致");
        }
    }

    private static byte[] EncodePng(byte[] rgba, int width, int height)
    {
        var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Png);
        var encoded = new byte[bound];
        Assert.True(ImageCodec.TryEncodePng(rgba, width, height, width * 4, PngEncodeOptions.Default, encoded, out var written, out var error), error.ToString());
        return encoded.AsSpan(0, written).ToArray();
    }
}