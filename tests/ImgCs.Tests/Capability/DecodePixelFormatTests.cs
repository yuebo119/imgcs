// 解码像素布局测试：PixelFormat 各布局与 RGBA 参考转换逐字节一致，容量与 stride 校验。
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Decode")]
[Trait("Category", "decode")]
public class DecodePixelFormatTests
{
    [Fact]
    public void DefaultPixelFormat_IsRgba32()
    {
        Assert.Equal(PixelFormat.Rgba32, DecodeOptions.Default.PixelFormat);
        Assert.Equal(default, DecodeOptions.Default.PixelFormat);
    }

    [Theory]
    [InlineData(PixelFormat.Rgba32, 4)]
    [InlineData(PixelFormat.Bgra32, 4)]
    [InlineData(PixelFormat.Rgb24, 3)]
    [InlineData(PixelFormat.Bgr24, 3)]
    [InlineData(PixelFormat.Gray8, 1)]
    public void GetBytesPerPixel_MatchesLayoutWidth(PixelFormat format, int expected)
    {
        Assert.Equal(expected, ImageCodec.GetBytesPerPixel(format));
    }

    [Fact]
    public void GetBytesPerPixel_UndefinedValue_ReturnsZero()
    {
        // 未定义枚举值返回 0，调用方据此判失败；0 不是合法每像素字节数。
        Assert.Equal(0, ImageCodec.GetBytesPerPixel((PixelFormat)99));
    }

    [Theory]
    [InlineData(PixelFormat.Rgba32, 4)]
    [InlineData(PixelFormat.Bgra32, 4)]
    [InlineData(PixelFormat.Rgb24, 3)]
    [InlineData(PixelFormat.Bgr24, 3)]
    [InlineData(PixelFormat.Gray8, 1)]
    public void DecodeInto_MatchesReferenceConversion(PixelFormat format, int bpp)
    {
        const int width = 37;
        const int height = 21;
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 21);
        var png = EncodePng(rgba, width, height);

        // 参考：先按默认 RGBA32 解码，再就地转目标布局。
        var reference = new byte[width * height * 4];
        Assert.True(ImageCodec.TryDecodeInto(png, reference, width * 4, out var refInfo, out var refErr, DecodeOptions.Default), refErr.ToString());
        Assert.Equal(width, refInfo.Width);
        var expected = Convert(reference, width, height, format);

        var destination = new byte[width * height * bpp];
        var options = new DecodeOptions { PixelFormat = format };
        Assert.True(ImageCodec.TryDecodeInto(png, destination, width * bpp, out var info, out var error, options), error.ToString());
        Assert.Equal(width, info.Width);
        Assert.Equal(height, info.Height);
        Assert.Equal(expected, destination);

        // 分配式入口：长度按目标 bpp。
        Assert.True(ImageCodec.TryDecode(png, out var allocated, out _, out var allocErr, options), allocErr.ToString());
        Assert.Equal(width * height * bpp, allocated.Length);
        Assert.Equal(expected, allocated);
    }

    [Fact]
    public void DecodeInto_NonRgba32_DestinationTooSmallWhenStrideShort()
    {
        const int width = 16;
        const int height = 16;
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, width, height, 5);
        var png = EncodePng(rgba, width, height);
        var options = new DecodeOptions { PixelFormat = PixelFormat.Rgb24 };

        // stride 少一字节
        var destination = new byte[width * height * 3];
        Assert.False(ImageCodec.TryDecodeInto(png, destination, width * 3 - 1, out _, out var error, options));
        Assert.Equal(DecodeError.DestinationTooSmall, error);

        // 长度少一字节
        var shortDestination = new byte[width * height * 3 - 1];
        Assert.False(ImageCodec.TryDecodeInto(png, shortDestination, width * 3, out _, out error, options));
        Assert.Equal(DecodeError.DestinationTooSmall, error);
    }

    [Fact]
    public void DecodeInto_OddSize_Gray8ExactLastRow()
    {
        const int width = 13;
        const int height = 7;
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 9);
        var png = EncodePng(rgba, width, height);
        var options = new DecodeOptions { PixelFormat = PixelFormat.Gray8 };

        // 末行只需 width 字节：精确容量应成功。
        var exact = new byte[width * (height - 1) + width];
        Assert.True(ImageCodec.TryDecodeInto(png, exact, width, out _, out var error, options), error.ToString());

        // 少一字节失败。
        var shortBuf = new byte[width * (height - 1) + width - 1];
        Assert.False(ImageCodec.TryDecodeInto(png, shortBuf, width, out _, out error, options));
        Assert.Equal(DecodeError.DestinationTooSmall, error);
    }

    private static byte[] EncodePng(byte[] rgba, int width, int height)
    {
        var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Png);
        var encoded = new byte[bound];
        Assert.True(ImageCodec.TryEncodePng(rgba, width, height, width * 4, PngEncodeOptions.Default, encoded, out var written, out var error), error.ToString());
        return encoded.AsSpan(0, written).ToArray();
    }

    private static byte[] Convert(byte[] rgba, int width, int height, PixelFormat format)
    {
        switch (format)
        {
            case PixelFormat.Rgba32:
                return rgba;
            case PixelFormat.Bgra32:
            {
                var dst = new byte[rgba.Length];
                for (var i = 0; i < rgba.Length; i += 4)
                {
                    dst[i] = rgba[i + 2];
                    dst[i + 1] = rgba[i + 1];
                    dst[i + 2] = rgba[i];
                    dst[i + 3] = rgba[i + 3];
                }

                return dst;
            }
            case PixelFormat.Rgb24:
            {
                var dst = new byte[width * height * 3];
                for (var i = 0; i < width * height; i++)
                {
                    dst[i * 3] = rgba[i * 4];
                    dst[i * 3 + 1] = rgba[i * 4 + 1];
                    dst[i * 3 + 2] = rgba[i * 4 + 2];
                }

                return dst;
            }
            case PixelFormat.Bgr24:
            {
                var dst = new byte[width * height * 3];
                for (var i = 0; i < width * height; i++)
                {
                    dst[i * 3] = rgba[i * 4 + 2];
                    dst[i * 3 + 1] = rgba[i * 4 + 1];
                    dst[i * 3 + 2] = rgba[i * 4];
                }

                return dst;
            }
            case PixelFormat.Gray8:
            {
                var dst = new byte[width * height];
                for (var i = 0; i < width * height; i++) dst[i] = rgba[i * 4];
                return dst;
            }
            default:
                throw new System.ArgumentOutOfRangeException(nameof(format));
        }
    }

    [Fact]
    public void ConvertLayout_CoversEveryDefinedPixelFormat()
    {
        // A-3：次版本新增 PixelFormat 值时，漏登记 bpp 或漏写转换分支都会让本用例变红。
        foreach (var format in Enum.GetValues<PixelFormat>())
        {
            var bpp = ImageCodec.GetBytesPerPixel(format);
            Assert.True(bpp > 0, $"{format} 缺每像素字节数登记");

            var source = new byte[4];
            var destination = new byte[bpp];
            Assert.True(
                FacadePost.ConvertLayout(source, new ImageInfo(ImageFormat.Png, 1, 1), destination, bpp, format, out var error),
                $"{format}: {error}");
        }
    }
}
