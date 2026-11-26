// 并行确定性测试（ADR-009 验证体系 V3）。
//
// 拦的是「可变的非 [ThreadStatic] 静态状态」：8 个线程并发编解码，产物与像素必须与串行逐字节一致。
// 现状依赖：BufferPool 用 ConcurrentBag 与 Interlocked（NFR-05 线程安全）、各格式的复用缓冲为
// [ThreadStatic] 单槽，故不需要改动即可通过；一旦有人把某个复用地带改成普通静态字段，本测试变红。
//
// 与 BufferPoolTests 共用集合「BufferPool」（DisableParallelization = true）：那边的池记账用例
// 断言全局计数在单次租还前后不变，与本测试的 8 线程池流量并发时必然互扰。
// 串行执行是对既有门禁的保护，不是对本测试的放宽。
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Facade")]
[Collection("BufferPool")]
public class ParallelDeterminismTests
{
    private const int Width = 64;
    private const int Height = 48;
    private const int Threads = 8;
    private const int IterationsPerThread = 3;

    private static readonly ImageFormat[] Formats =
    [
        ImageFormat.Png,
        ImageFormat.Jpeg,
        ImageFormat.Gif,
        ImageFormat.Webp,
        ImageFormat.Tiff,
    ];

    private static (byte[] Encoded, byte[] Decoded) RunOnce(byte[] source, ImageFormat format)
    {
        var maxSize = ImageCodec.GetMaxEncodedSize(Width, Height, format, null);
        var product = new byte[maxSize];
        Assert.True(
            ImageCodec.TryEncode(source, Width, Height, Width * 4, format, null, product, out var written, out var encodeError),
            $"{format} 编码失败：{encodeError}");

        var encoded = product.AsSpan(0, written).ToArray();
        var decoded = new byte[Width * Height * 4];
        Assert.True(
            ImageCodec.TryDecodeInto(encoded, decoded, Width * 4, out _, out var decodeError),
            $"{format} 解码失败：{decodeError}");
        return (encoded, decoded);
    }

    private static string FirstDifference(byte[] expected, byte[] actual)
    {
        var limit = Math.Min(expected.Length, actual.Length);
        for (var i = 0; i < limit; i++)
        {
            if (expected[i] != actual[i])
            {
                return $"首差 {i} 值 {expected[i]}→{actual[i]} 异 {CountDifferences(expected, actual)}/{expected.Length}";
            }
        }

        return expected.Length == actual.Length ? "无差异" : $"长度不同：期望 {expected.Length} 实际 {actual.Length}";
    }

    private static int CountDifferences(byte[] expected, byte[] actual)
    {
        var limit = Math.Min(expected.Length, actual.Length);
        var count = 0;
        for (var i = 0; i < limit; i++)
        {
            if (expected[i] != actual[i]) count++;
        }

        return count + Math.Abs(expected.Length - actual.Length);
    }

    [Fact]
    public void ConcurrentEncodeDecode_MatchesSerial()
    {
        var source = TestCorpus.Build(TestCorpusProfile.PhotoLike, Width, Height, 0x5EED);

        var expected = new Dictionary<ImageFormat, (byte[] Encoded, byte[] Decoded)>();
        foreach (var format in Formats)
        {
            expected[format] = RunOnce(source, format);
        }

        var mismatches = new System.Collections.Concurrent.ConcurrentBag<string>();
        Parallel.For(0, Threads, new ParallelOptions { MaxDegreeOfParallelism = Threads }, worker =>
        {
            for (var iteration = 0; iteration < IterationsPerThread; iteration++)
            {
                foreach (var format in Formats)
                {
                    var actual = RunOnce(source, format);
                    if (!actual.Encoded.AsSpan().SequenceEqual(expected[format].Encoded))
                    {
                        mismatches.Add($"{format} 编码产物在 worker {worker} 第 {iteration} 轮与串行不一致（{FirstDifference(expected[format].Encoded, actual.Encoded)}）");
                    }

                    if (!actual.Decoded.AsSpan().SequenceEqual(expected[format].Decoded))
                    {
                        mismatches.Add($"{format} 解码像素在 worker {worker} 第 {iteration} 轮与串行不一致（{FirstDifference(expected[format].Decoded, actual.Decoded)}）");
                    }
                }
            }
        });

        Assert.Empty(mismatches);
    }

    [Fact]
    public void ConcurrentStreamEntries_AreDeterministic()
    {
        var source = TestCorpus.Build(TestCorpusProfile.UiLowEntropy, Width, Height, 0xBEEF);

        using var serialOutput = new MemoryStream();
        Assert.True(ImageCodec.TryEncode(source, Width, Height, Width * 4, ImageFormat.Png, null, serialOutput, out _, out var encodeError), encodeError.ToString());
        var expected = serialOutput.ToArray();

        var mismatches = new System.Collections.Concurrent.ConcurrentBag<string>();
        Parallel.For(0, Threads, new ParallelOptions { MaxDegreeOfParallelism = Threads }, worker =>
        {
            for (var iteration = 0; iteration < IterationsPerThread; iteration++)
            {
                using var output = new MemoryStream();
                if (!ImageCodec.TryEncode(source, Width, Height, Width * 4, ImageFormat.Png, null, output, out _, out _) ||
                    !output.ToArray().AsSpan().SequenceEqual(expected))
                {
                    mismatches.Add($"PNG 流编码在 worker {worker} 第 {iteration} 轮与串行不一致");
                    continue;
                }

                using var input = new MemoryStream(expected);
                if (!ImageCodec.TryDecode(input, out var decoded, out _, out _) || !decoded.AsSpan().SequenceEqual(source))
                {
                    mismatches.Add($"PNG 流解码在 worker {worker} 第 {iteration} 轮与串行不一致");
                }
            }
        });

        Assert.Empty(mismatches);
    }
}
