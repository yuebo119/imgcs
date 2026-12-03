// WebP 无损编解码测试：对拍 Sdcb 的无损编码与解码。
using ImgCs.TestKit;
using Sdcb.SimdCodecs;
using Sdcb.SimdCodecs.Abstractions;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;
using Sw = Sdcb.SimdCodecs.Webp;

namespace ImgCs.Tests;

[Trait("Category", "Webp")]
[Trait("Category", "webp")]
public class WebpLosslessTests
{
    [Theory]
    [InlineData(16, 16)]
    [InlineData(37, 21)]
    [InlineData(64, 64)]
    public void DecodesReferenceEncodedLosslessWebp(int width, int height)
    {
        var rgba = MakeRgba(width, height);
        var webp = EncodeLossless(rgba, width, height);

        var destination = new byte[width * height * 4];
        Assert.True(ImageCodec.TryDecodeInto(webp, destination, width * 4, out var info, out var error, DecodeOptions.Default), error.ToString());
        Assert.Equal(ImageFormat.Webp, info.Format);
        Assert.Equal(width, info.Width);
        Assert.Equal(height, info.Height);
        Assert.Equal(rgba, destination);
    }

    [Fact]
    public void DecodesLosslessWithAlpha()
    {
        const int width = 23;
        const int height = 17;
        var rgba = MakeRgba(width, height);
        for (var i = 0; i < width * height; i += 3) rgba[i * 4 + 3] = (byte)(i % 256);

        var webp = EncodeLossless(rgba, width, height);
        var destination = new byte[width * height * 4];
        Assert.True(ImageCodec.TryDecodeInto(webp, destination, width * 4, out _, out var error, DecodeOptions.Default), error.ToString());

        // 完全透明像素的 RGB 允许归一化为 0（参考编码链路也会这样做），其余像素必须逐字节一致
        for (var i = 0; i < width * height; i++)
        {
            if (rgba[i * 4 + 3] == 0) continue;
            Assert.Equal(rgba.AsSpan(i * 4, 4).ToArray(), destination.AsSpan(i * 4, 4).ToArray());
        }
    }

    [Fact]
    public void TruncatedWebp_Fails()
    {
        var rgba = MakeRgba(16, 16);
        var webp = EncodeLossless(rgba, 16, 16);
        var destination = new byte[16 * 16 * 4];
        Assert.False(ImageCodec.TryDecodeInto(webp.AsSpan(0, webp.Length / 2), destination, 64, out _, out var error, DecodeOptions.Default));
        Assert.NotEqual(DecodeError.None, error);
    }

    [Fact]
    public void TruncatedAfterCodeTables_Fails()
    {
        // P0-B03：截断点落在码表之后时，位读器在 EOF 返回 0，解码器曾把剩余像素按 0 符号
        // 填充并返回成功。尾部 1..4 字节逐字节截断都必须失败（末尾若只剩补齐位，说明该流本身可疑）。
        var rgba = MakeRgba(32, 32);
        var webp = EncodeOursLossless(rgba, 32, 32);
        for (var cut = 1; cut <= 4; cut++)
        {
            var truncated = webp.AsSpan(0, webp.Length - cut).ToArray();
            var destination = new byte[32 * 32 * 4];
            Assert.False(ImageCodec.TryDecodeInto(truncated, destination, 32 * 4, out _, out var error, DecodeOptions.Default), $"尾部截断 {cut} 字节仍解码成功");
            Assert.NotEqual(DecodeError.None, error);
        }
    }

    [Theory]
    [InlineData(16, 16)]
    [InlineData(37, 21)]
    [InlineData(64, 64)]
    public void OursLosslessProduct_DecodesWithIndependentImplementations(int width, int height)
    {
        // 编码键此前只验长度（P0-D01），产物合法性没有跨实现证据：调色板子图的 distance 码表
        // 曾写出 40 个零码长（空表），本库解码器容忍、ImageSharp 与 libwebp 都拒绝。
        // 这里用两个独立实现读回本库产物并逐像素比对，锁定「产物必须是合法无损 WebP」。
        var rgba = MakeRgba(width, height);
        var webp = EncodeOursLossless(rgba, width, height);

        using (var image = Image.Load<Rgba32>(new MemoryStream(webp)))
        {
            Assert.Equal(width, image.Width);
            Assert.Equal(height, image.Height);
            var pixels = new byte[width * height * 4];
            image.CopyPixelDataTo(pixels);
            Assert.Equal(rgba, pixels);
        }

        Assert.Equal(rgba, DecodeWithSdcb(webp));
    }

    private static byte[] DecodeWithSdcb(byte[] webp)
    {
        using var decoded = ImageCodecs.Decode(webp, Sdcb.SimdCodecs.Abstractions.PixelFormat.Rgba32);
        return decoded.Pixels.ToArray();
    }

    private static byte[] EncodeOursLossless(byte[] rgba, int width, int height)
    {
        var buffer = new byte[ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Webp)];
        Assert.True(ImageCodec.TryEncodeWebp(rgba, width, height, width * 4, buffer, out var written, out var error), error.ToString());
        return buffer.AsSpan(0, written).ToArray();
    }

    private static byte[] MakeRgba(int width, int height)
    {
        // 使用低熵语料（少量颜色），同时覆盖字面量/回溯/颜色缓存路径。
        var rgba = TestCorpus.Build(TestCorpusProfile.UiLowEntropy, width, height, 41);
        for (var i = 0; i < width * height; i++) rgba[i * 4 + 3] = 255;
        return rgba;
    }

    private static byte[] EncodeLossless(byte[] rgba, int width, int height)
    {
        using var image = Image.LoadPixelData<Rgba32>(rgba, width, height);
        using var pngStream = new MemoryStream();
        image.Save(pngStream, new PngEncoder());
        using var decoded = ImageCodecs.Decode(pngStream.ToArray(), Sdcb.SimdCodecs.Abstractions.PixelFormat.Rgba32);
        using var output = new MemoryStream();
        ImageCodecs.Encode(decoded.Pixels, decoded.Width, decoded.Height, decoded.Format, Sdcb.SimdCodecs.Abstractions.ImageFormat.Webp, output, decoded.Stride, new Sw.WebpLosslessEncodeOptions(), metadata: null);
        return output.ToArray();
    }
}
