// 并行确定性测试（ADR-009 验证体系 V3）。
//
// 拦的是「可变的非 [ThreadStatic] 静态状态」：8 个线程并发编解码，产物与像素必须与串行逐字节一致。
// 现状依赖：BufferPool 用 ConcurrentBag 与 Interlocked（NFR-05 线程安全）、各格式的复用缓冲为
// [ThreadStatic] 单槽，故不需要改动即可通过；一旦有人把某个复用地带改成普通静态字段，本测试变红。
//
// 与 BufferPoolTests 共用集合「BufferPool」（DisableParallelization = true）：那边的池记账用例
// 断言全局计数在单次租还前后不变，与本测试的 8 线程池流量并发时必然互扰。
// 串行执行是对既有门禁的保护，不是对本测试的放宽。
using System.Collections.Concurrent;
using ImgCs.Core;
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

    private static bool TryEncode(byte[] source, ImageFormat format, byte[] destination, out int written, out EncodeError error)
    {
        return format switch
        {
            ImageFormat.Jpeg => ImageCodec.TryEncodeJpeg(source, Width, Height, Width * 4, JpegEncodeOptions.Default, destination, out written, out error),
            ImageFormat.Png => ImageCodec.TryEncodePng(source, Width, Height, Width * 4, PngEncodeOptions.Default, destination, out written, out error),
            ImageFormat.Gif => ImageCodec.TryEncodeGif(source, Width, Height, Width * 4, GifEncodeOptions.Default, destination, out written, out error),
            ImageFormat.Bmp => ImageCodec.TryEncodeBmp(source, Width, Height, Width * 4, BmpEncodeOptions.Default, destination, out written, out error),
            ImageFormat.Tiff => ImageCodec.TryEncodeTiff(source, Width, Height, Width * 4, TiffEncodeOptions.Default, destination, out written, out error),
            ImageFormat.Webp => ImageCodec.TryEncodeWebp(source, Width, Height, Width * 4, destination, out written, out error),
            ImageFormat.Qoi => ImageCodec.TryEncodeQoi(source, Width, Height, Width * 4, destination, out written, out error),
            ImageFormat.Tga => ImageCodec.TryEncodeTga(source, Width, Height, Width * 4, TgaEncodeOptions.Default, destination, out written, out error),
            ImageFormat.Pbm => ImageCodec.TryEncodePbm(source, Width, Height, Width * 4, PbmEncodeOptions.Default, destination, out written, out error),
            _ => throw new ArgumentOutOfRangeException(nameof(format)),
        };
    }

    private static (byte[] Encoded, byte[] Decoded) RunOnce(byte[] source, ImageFormat format)
    {
        var maxSize = ImageCodec.GetMaxEncodedSize(Width, Height, format);
        var product = new byte[maxSize];
        Assert.True(
            TryEncode(source, format, product, out var written, out var encodeError),
            $"{format} 编码失败：{encodeError}");

        var encoded = product.AsSpan(0, written).ToArray();
        var decoded = new byte[Width * Height * 4];
        Assert.True(
            ImageCodec.TryDecodeInto(encoded, decoded, Width * 4, out _, out var decodeError, DecodeOptions.Default),
            $"{format} 解码失败：{decodeError}");
        return (encoded, decoded);
    }

    /// <summary>已知两侧不等时，定位第一处差异并给出差异总数（诊断用）。</summary>
    private static string DescribeDifference(byte[] expected, byte[] actual)
    {
        for (var i = 0; i < Math.Min(expected.Length, actual.Length); i++)
        {
            if (expected[i] != actual[i])
            {
                return $"首差 {i} 值 {expected[i]}→{actual[i]} 异 {CountDifferences(expected, actual)}/{expected.Length}";
            }
        }

        return $"长度不同：期望 {expected.Length} 实际 {actual.Length}";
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

        var mismatches = new ConcurrentBag<string>();
        Parallel.For(0, Threads, new ParallelOptions { MaxDegreeOfParallelism = Threads }, worker =>
        {
            for (var iteration = 0; iteration < IterationsPerThread; iteration++)
            {
                foreach (var format in Formats)
                {
                    var actual = RunOnce(source, format);
                    if (!actual.Encoded.AsSpan().SequenceEqual(expected[format].Encoded))
                    {
                        mismatches.Add($"{format} 编码产物在 worker {worker} 第 {iteration} 轮与串行不一致（{DescribeDifference(expected[format].Encoded, actual.Encoded)}）");
                    }

                    if (!actual.Decoded.AsSpan().SequenceEqual(expected[format].Decoded))
                    {
                        mismatches.Add($"{format} 解码像素在 worker {worker} 第 {iteration} 轮与串行不一致（{DescribeDifference(expected[format].Decoded, actual.Decoded)}）");
                    }
                }
            }
        });

        Assert.Empty(mismatches);
    }

    /// <summary>
    /// 诊断开启态的并行解码：Timing 为 [ThreadStatic]，段归因数值与 PNG 直方图也按线程隔离。
    /// 本用例让每个 worker 各自开启 Timing 后并发解码同一 PNG，输出必须与串行一致且不抛异常。
    /// </summary>
    [Fact]
    public void ConcurrentPngDecode_WithTimingEnabled_MatchesSerial()
    {
        var source = TestCorpus.Build(TestCorpusProfile.PhotoLike, Width, Height, 0x71A1);
        var maxSize = ImageCodec.GetMaxEncodedSize(Width, Height, ImageFormat.Png);
        var product = new byte[maxSize];
        Assert.True(ImageCodec.TryEncodePng(source, Width, Height, Width * 4, PngEncodeOptions.Default, product, out var written, out var encodeError), encodeError.ToString());
        var encoded = product.AsSpan(0, written).ToArray();

        var expected = new byte[Width * Height * 4];
        Assert.True(ImageCodec.TryDecodeInto(encoded, expected, Width * 4, out _, out var decodeError), decodeError.ToString());

        var mismatches = new ConcurrentBag<string>();
        Parallel.For(0, Threads, new ParallelOptions { MaxDegreeOfParallelism = Threads }, worker =>
        {
            Diagnostics.Timing = true;
            try
            {
                for (var iteration = 0; iteration < IterationsPerThread; iteration++)
                {
                    var actual = new byte[Width * Height * 4];
                    Assert.True(ImageCodec.TryDecodeInto(encoded, actual, Width * 4, out _, out var error), error.ToString());
                    if (!actual.AsSpan().SequenceEqual(expected))
                    {
                        mismatches.Add($"worker {worker} 第 {iteration} 轮像素不一致（{DescribeDifference(expected, actual)}）");
                    }
                }
            }
            finally
            {
                Diagnostics.Timing = false;
            }
        });

        Assert.Empty(mismatches);
    }
}
