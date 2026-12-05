// WebP 有损编码与对照编码器的三条 spike 判据（体积 / PSNR / 耗时）对比。
// 同语料、同质量参数；比值为 ours / reference。判据见 ADR-026 与 docs/design/webp-lossy-milestone-2026-12-05.md。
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
    private readonly ITestOutputHelper _output;

    public WebpLossyParityTests(ITestOutputHelper output) => _output = output;

    // W0-2 基线矩阵（ADR-026）：q75 六语料五尺寸作主判据；q50/q90 在 128x96 与 512x512 两档跑质量阶梯。
    public static IEnumerable<object[]> ParityCases()
    {
        var profiles = new[]
        {
            TestCorpusProfile.PhotoLike,
            TestCorpusProfile.UiLowEntropy,
            TestCorpusProfile.Gradient,
            TestCorpusProfile.WhiteNoise,
            TestCorpusProfile.TextLike,
            TestCorpusProfile.MixedPanels,
        };
        var mainSizes = new[] { (64, 64), (128, 96), (256, 256), (512, 512), (17, 13) };
        foreach (var profile in profiles)
        {
            foreach (var (width, height) in mainSizes)
                yield return new object[] { profile, width, height, 75 };
        }

        foreach (var profile in profiles)
        {
            foreach (var (width, height) in new[] { (128, 96), (512, 512) })
            {
                yield return new object[] { profile, width, height, 50 };
                yield return new object[] { profile, width, height, 90 };
            }
        }
    }

    [Theory]
    [MemberData(nameof(ParityCases))]
    public void Parity_SizeAndPsnr(TestCorpusProfile profile, int width, int height, int quality)
    {
        var rgba = TestCorpus.Build(profile, width, height, 7);

        var ours = EncodeOurs(rgba, width, height, quality);
        // ADR-026 判据口径：两侧产物统一用对照解码器解码，避免本库解码器差异混入 PSNR 差。
        var oursDecoded = DecodeReference(ours, width, height);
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

        // 结构化基线行供 W0-2 数据入库解析，字段顺序固定。
        _output.WriteLine(
            $"PARITY|{profile}|{width}|{height}|{quality}|{sizeRatio:F4}|{psnrDelta:F4}|{timeRatio:F4}|{ours.Length}|{reference.Length}|{oursMs:F4}|{refMs:F4}");

        // W0-2 是基线测量而不是达标判定：阈值只防灾难性回归，公开判据（体积中位 ≤1.30 / 最差 ≤1.40、
        // PSNR ≤0.5 dB）在 W4-4 判定。首测已暴露 Gradient 体积 13.6×、WhiteNoise PSNR 差 −4.7 dB，
        // 见 bench/results/webp-lossy-baseline-2026-12-05.json 与里程碑文档第 2 节。
        Assert.True(psnrDelta >= -6.0, $"{profile} {width}x{height} q{quality}: PSNR 差 {psnrDelta:F2} dB（ours {oursSummary.Psnr:F2} / ref {referenceSummary.Psnr:F2}）");
        Assert.True(timeRatio <= 3.0, $"{profile} {width}x{height} q{quality}: 耗时比 {timeRatio:F2}（ours {oursMs:F3}ms / ref {refMs:F3}ms）");
        Assert.True(sizeRatio <= 20.0, $"{profile} {width}x{height} q{quality}: 体积比 {sizeRatio:F2}（ours {ours.Length} / ref {reference.Length}）");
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
