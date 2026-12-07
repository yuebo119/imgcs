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

        // 诊断：本库解码器解 ours 产物的 PSNR。与对照解码器口径差 >0.5 dB 说明产物有规范歧义
        // （自洽但不是标准解码），此时 PSNR 判据不能直接归因于编码效率。
        double selfPsnr;
        if (ImageCodec.TryDecode(ours, out var selfPixels, out _, out _))
        {
            selfPsnr = RgbPsnr(rgba, selfPixels);
        }
        else
        {
            selfPsnr = double.NaN;
        }

        var reference = EncodeReference(rgba, width, height, quality);
        var referenceDecoded = DecodeReference(reference, width, height);

        // 体积与 PSNR 的口径对 alpha 保持一致：两侧的透明通道处理方式不同（本库有非不透明像素
        // 就写 ALPH，对照按自己的启发式决定），直接比总字节与 RGBA 均方误差会把 alpha 策略差
        // 混进有损编码的判据。体积只比 VP8 chunk，PSNR 只比 RGB 三通道，alpha 由独立的功能
        // 用例校验逐像素一致。
        var oursPayload = Vp8PayloadSize(ours);
        var refPayload = Vp8PayloadSize(reference);
        var sizeRatio = (double)oursPayload / refPayload;
        var psnrDelta = RgbPsnr(rgba, oursDecoded) - RgbPsnr(rgba, referenceDecoded);
        var totalRatio = (double)ours.Length / reference.Length;

        // 耗时：同进程交替多轮取最短（去噪），ours 与 reference 各测。
        var oursMs = MeasureBest(() => EncodeOurs(rgba, width, height, quality), 8);
        var refMs = MeasureBest(() => EncodeReference(rgba, width, height, quality), 8);
        var timeRatio = oursMs / refMs;

        // 结构化基线行供 W0-2 数据入库解析，字段顺序固定：bytes 与 sizeRatio 是 VP8 chunk 口径，
        // totalRatio 是含 ALPH 的总长比（诊断用，不作判据）。
        var parityLine =
            $"PARITY|{profile}|{width}|{height}|{quality}|{sizeRatio:F4}|{psnrDelta:F4}|{timeRatio:F4}|{oursPayload}|{refPayload}|{oursMs:F4}|{refMs:F4}|{totalRatio:F4}";
        _output.WriteLine(parityLine);
        var selfLine = $"SELFDEC|{profile}|{width}|{height}|{quality}|{RgbPsnr(rgba, oursDecoded):F4}|{selfPsnr:F4}";
        _output.WriteLine(selfLine);

        // W4-4 判定需要可解析的批量数据；设 WEBP_LOSSY_DUMP=<path> 时追加一行。
        var dumpPath = Environment.GetEnvironmentVariable("WEBP_LOSSY_DUMP");
        if (!string.IsNullOrEmpty(dumpPath))
        {
            File.AppendAllText(dumpPath, parityLine + Environment.NewLine + selfLine + Environment.NewLine);
        }

        // 阈值只防灾难性回归，公开判据（体积中位 ≤1.30 / 最差 ≤1.40、PSNR ≤0.5 dB）在 W4-4 判定。
        // 耗时比在共享 CI runner 上会随 CPU 竞争波动（2026-12-07 macos-15-intel 出现 5.64 的假红，
        // 同提交重跑通过）；正式性能判定走 bench 矩阵与 ab-verify 的同批比值口径，本断言只拦
        // 数量级回归，因此 CI 环境放宽到 8×，本地开发机保留 3×。
        var maxTimeRatio = Environment.GetEnvironmentVariable("CI") == "true" ? 8.0 : 3.0;
        Assert.True(psnrDelta >= -6.0, $"{profile} {width}x{height} q{quality}: PSNR 差 {psnrDelta:F2} dB（RGB 口径）");
        Assert.True(timeRatio <= maxTimeRatio, $"{profile} {width}x{height} q{quality}: 耗时比 {timeRatio:F2}（ours {oursMs:F3}ms / ref {refMs:F3}ms，阈值 {maxTimeRatio:F1}）");
        Assert.True(sizeRatio <= 20.0, $"{profile} {width}x{height} q{quality}: 体积比 {sizeRatio:F2}（ours {oursPayload} / ref {refPayload}）");
    }

    /// <summary>取 RIFF 里 VP8 chunk 的数据长度；找不到时退回整段长度。</summary>
    private static int Vp8PayloadSize(byte[] webp)
    {
        var position = 12;
        while (position + 8 <= webp.Length)
        {
            var size = BitConverter.ToInt32(webp, position + 4);
            if (webp[position] == 'V' && webp[position + 1] == 'P' && webp[position + 2] == '8' && webp[position + 3] == ' ')
            {
                return size;
            }

            position += 8 + size + (size & 1);
        }

        return webp.Length;
    }

    /// <summary>RGB 三通道 PSNR（alpha 不计入）。</summary>
    private static double RgbPsnr(byte[] original, byte[] decoded)
    {
        var sum = 0.0;
        var pixels = original.Length / 4;
        for (var i = 0; i < original.Length; i += 4)
        {
            var dr = original[i] - decoded[i];
            var dg = original[i + 1] - decoded[i + 1];
            var db = original[i + 2] - decoded[i + 2];
            sum += (dr * dr) + (dg * dg) + (db * db);
        }

        var mse = sum / (pixels * 3.0);
        return mse <= 0 ? double.PositiveInfinity : 10 * Math.Log10(255.0 * 255.0 / mse);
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
