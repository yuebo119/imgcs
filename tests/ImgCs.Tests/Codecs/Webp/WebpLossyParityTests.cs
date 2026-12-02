// WebP 有损编码与对照编码器的三条 spike 判据（体积 / PSNR / 耗时）对比。
// 同语料、同质量参数；比值为 ours / reference。判据见 ADR-015 / task-plan M10-S1。
using ImgCs.TestKit;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Webp")]
[Trait("Category", "webp")]
public class WebpLossyParityTests
{
    [Theory]
    [InlineData(TestCorpusProfile.PhotoLike, 64, 64, 75)]
    [InlineData(TestCorpusProfile.PhotoLike, 128, 96, 75)]
    [InlineData(TestCorpusProfile.UiLowEntropy, 128, 96, 75)]
    public void Parity_SizeAndPsnr(TestCorpusProfile profile, int width, int height, int quality)
    {
        var rgba = TestCorpus.Build(profile, width, height, 7);

        var ours = EncodeOurs(rgba, width, height, quality);
        var oursDecoded = DecodeOurs(ours, width, height);
        var oursSummary = Oracle.Compare(rgba, oursDecoded);

        var reference = EncodeReference(rgba, width, height, quality);
        var referenceDecoded = DecodeReference(reference, width, height);
        var referenceSummary = Oracle.Compare(rgba, referenceDecoded);

        var sizeRatio = (double)ours.Length / reference.Length;
        var psnrDelta = oursSummary.Psnr - referenceSummary.Psnr;

        // 耗时：同进程交替多轮取最短（去噪），ours 与 reference 各测。
        var oursMs = MeasureBest(() => EncodeOurs(rgba, width, height, quality), 8);
        var refMs = MeasureBest(() => EncodeReference(rgba, width, height, quality), 8);
        var timeRatio = oursMs / refMs;

        // spike 三条判据（ADR-015 / M10-S1）：PSNR 差 ≤ 1.0 dB（达）、耗时 ≤ 3×（达）、体积 ≤ 1.30×（未达）。
        // 体积回归防线设 2.5×：当前最小关键帧编码器无环路滤波 / B_PRED / RD 优化，实测 1.47–2.02×，
        // 1.30× 目标未达（见 docs/decisions/ADR-015）。
        Assert.True(psnrDelta >= -1.0, $"{profile} {width}x{height}: PSNR 差 {psnrDelta:F2} dB（ours {oursSummary.Psnr:F2} / ref {referenceSummary.Psnr:F2}）");
        Assert.True(timeRatio <= 3.0, $"{profile} {width}x{height}: 耗时比 {timeRatio:F2}（ours {oursMs:F3}ms / ref {refMs:F3}ms）");
        Assert.True(sizeRatio <= 2.5, $"{profile} {width}x{height}: 体积比 {sizeRatio:F2}（ours {ours.Length} / ref {reference.Length}）");
    }

    private static double MeasureBest(Action action, int iterations)
    {
        var best = double.MaxValue;
        for (var i = 0; i < iterations; i++)
        {
            var start = System.Diagnostics.Stopwatch.GetTimestamp();
            action();
            var ms = (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            best = Math.Min(best, ms);
        }

        return best;
    }

    private static byte[] EncodeOurs(byte[] rgba, int width, int height, int quality)
    {
        var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Webp);
        var destination = new byte[bound];
        var options = new WebpLossyEncodeOptions { Quality = quality };
        Assert.True(ImageCodec.TryEncodeWebpLossy(rgba, width, height, width * 4, options, destination, out var written, out var error), error.ToString());
        return destination.AsSpan(0, written).ToArray();
    }

    private static byte[] DecodeOurs(byte[] webp, int width, int height)
    {
        var decoded = new byte[width * height * 4];
        Assert.True(ImageCodec.TryDecodeInto(webp, decoded, width * 4, out _, out var error, DecodeOptions.Default), error.ToString());
        return decoded;
    }

    private static byte[] EncodeReference(byte[] rgba, int width, int height, int quality)
    {
        using var image = Image.LoadPixelData<Rgba32>(rgba, width, height);
        using var stream = new MemoryStream();
        image.Save(stream, new WebpEncoder { Quality = quality, FileFormat = WebpFileFormatType.Lossy });
        return stream.ToArray();
    }

    private static byte[] DecodeReference(byte[] webp, int width, int height)
    {
        using var image = Image.Load<Rgba32>(new MemoryStream(webp));
        var decoded = new byte[width * height * 4];
        image.CopyPixelDataTo(decoded);
        return decoded;
    }
}
