// WebP 有损解码测试：与独立解码实现对照（不同实现的上采样与色彩舍入允许小差异）。
using ImgCs.TestKit;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Webp")]
[Trait("Category", "webp")]
public class WebpLossyTests
{
    [Theory]
    [InlineData(16, 16, 75)]
    [InlineData(32, 32, 75)]
    [InlineData(64, 48, 90)]
    [InlineData(17, 13, 50)]
    [InlineData(37, 21, 60)]
    public void DecodesReferenceEncodedLossyWebp(int width, int height, int quality)
    {
        var webp = EncodeLossy(BuildGradient(width, height), width, height, quality);

        var info = ReadInfo(webp);
        Assert.Equal(ImageFormat.Webp, info.Format);
        Assert.Equal(width, info.Width);
        Assert.Equal(height, info.Height);

        var (ours, reference) = DecodeBoth(webp, width, height);
        var summary = Oracle.Compare(reference, ours);
        Assert.True(summary.Psnr >= 38, $"{width}x{height} q{quality} PSNR {summary.Psnr:F2} dB 低于 38 dB");
        // 跨实现诊断口径：上采样与 YUV→RGB 舍入口径不同，x64 实测上界 8 LSB；
        // ARM64 上两边实现各自切换 SIMD/标量形态，实测最大 9 LSB（2026-12-06 CI）。
        // 本库解码路径自身在向量与标量两种形态下逐值一致（Vp8IdctEquivalenceTests 锁定），
        // 该判据定位是跨实现诊断；产品判据由 Vp8DecoderConformanceTests（PSNR ≥45、maxErr ≤2）承担。
        Assert.True(summary.MaxAbsoluteError <= 9, $"{width}x{height} q{quality} 最大误差 {summary.MaxAbsoluteError} 超过跨实现诊断上界 9 LSB");
    }

    // 已知测试缺口（2026-11-22 登记）：Y2 上下文在 B_PRED skip 时的清理（RFC 6386 20.4
    // reset_mb_context 的第 8 项只在 mode != B_PRED 时清）曾长期错误，表现为 1920×1080 渐变图
    // PSNR 9.01 dB（首行 43.81 dB 完全正确、首个 B_PRED skip 之后整幅错）。
    // 修复已生效（同图 44.87 dB），但**无法用程序内构造锁定**：该缺陷只在「存在 B_PRED 且 skip」
    // 的流上暴露，而 ImageSharp 在测试可用尺寸下不产出该组合（已试 128×256、512×512、
    // 1920×192 与五种语料）。锁定手段是 bench 的 tmp/grad-imagesharp.webp（229 个 B_PRED skip，
    // 由对照编码器产出），但它 39.6 KB 且属外部产物，未入库。
    // 未写「会通过但不检查该缺陷」的测试，以免造成假绿。

    [Fact]
    public void LoopFilter_RunsOnReferenceEncodedStream()
    {
        // P0-B04：环路滤波接入后，对照编码器产出的流应触发非零滤波强度。
        // 该断言锁定「滤波在解码主流程中被调用」，避免再次退化成死代码。
        var webp = EncodeLossy(BuildGradient(64, 64), 64, 64, 75);
        var destination = new byte[64 * 64 * 4];
        Assert.True(ImageCodec.TryDecodeInto(webp, destination, 64 * 4, out _, out var error, DecodeOptions.Default), error.ToString());
        Assert.True(ImgCs.Codecs.Webp.Vp8.Vp8Decoder.FilterStats.Active > 0, $"对照编码流未激活滤波：{ImgCs.Codecs.Webp.Vp8.Vp8Decoder.FilterStats}");
    }

    [Fact]
    public void LossyWebpWithAlpha_KeepsAlpha()
    {
        const int width = 24;
        const int height = 20;
        var rgba = BuildGradient(width, height);
        for (var i = 0; i < width * height; i++) rgba[i * 4 + 3] = (byte)((i * 37) % 256);

        var webp = EncodeLossy(rgba, width, height, 80);
        var destination = new byte[width * height * 4];
        Assert.True(ImageCodec.TryDecodeInto(webp, destination, width * 4, out var info, out var error, DecodeOptions.Default), error.ToString());
        Assert.True(info.HasAlpha);

        var maxAlphaError = 0;
        for (var i = 0; i < width * height; i++)
        {
            maxAlphaError = Math.Max(maxAlphaError, Math.Abs(destination[i * 4 + 3] - rgba[i * 4 + 3]));
        }

        // ALPH 为无损分量；允许上采样无关的逐字节一致（若容器未带 ALPH 则整幅为 255，下面的断言会失败）
        Assert.True(maxAlphaError == 0, $"alpha 最大误差 {maxAlphaError}");
    }

    [Fact]
    public void TruncatedLossyWebp_Fails()
    {
        var webp = EncodeLossy(BuildGradient(32, 32), 32, 32, 75);
        var destination = new byte[32 * 32 * 4];
        Assert.False(ImageCodec.TryDecodeInto(webp.AsSpan(0, webp.Length / 2), destination, 128, out _, out var error, DecodeOptions.Default));
        Assert.NotEqual(DecodeError.None, error);
    }

    private static byte[] BuildGradient(int width, int height)
    {
        var rgba = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            rgba[i * 4] = (byte)((i * 5) & 0xFF);
            rgba[i * 4 + 1] = (byte)((i * 3) & 0xFF);
            rgba[i * 4 + 2] = (byte)((i * 11) & 0xFF);
            rgba[i * 4 + 3] = 255;
        }

        return rgba;
    }

    private static byte[] EncodeLossy(byte[] rgba, int width, int height, int quality)
    {
        using var image = Image.LoadPixelData<Rgba32>(rgba, width, height);
        using var stream = new MemoryStream();
        image.Save(stream, new WebpEncoder { Quality = quality, FileFormat = WebpFileFormatType.Lossy });
        return stream.ToArray();
    }

    private static ImageInfo ReadInfo(byte[] webp)
    {
        Assert.True(ImageCodec.TryReadInfo(webp, out var info, out var error, DecodeOptions.Default), error.ToString());
        return info;
    }

    private static (byte[] Ours, byte[] Reference) DecodeBoth(byte[] webp, int width, int height)
    {
        var ours = new byte[width * height * 4];
        Assert.True(ImageCodec.TryDecodeInto(webp, ours, width * 4, out _, out var error, DecodeOptions.Default), error.ToString());

        using var image = Image.Load<Rgba32>(new MemoryStream(webp));
        var reference = new byte[width * height * 4];
        image.CopyPixelDataTo(reference);
        return (ours, reference);
    }
}
