// BCL 压缩封装成本探针（D0-05）：同进程 ABBA 交替，24 轮取末 6 轮中位。
//
// 比较四组同批路径：
// 1. 可压缩数据：自适应 TryCompressTo 对直接 BCL Optimal，产物应逐字节一致；
// 2. 不可压缩数据：自适应 Compress 对直接 BCL Optimal，衡量不可压缩快路径收益；
// 3. 可压缩数据：ZLibDecoder 跨度入口对 ZLibStream 包装，衡量 inflate 封装成本；
// 4. 不可压缩数据：同一 inflate 对照，避免只覆盖高压缩率形态。
//
// 本探针只测量 BCL 与现有封装，不读取或推断任何外部实现内部结构。
using System.Buffers;
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using ImgCs.Core;
using ImgCs.Primitives.Memory;
using ImgCs.TestKit;

namespace ImgCs.Benchmarks;

internal static class ZlibOverheadProbe
{
    private const int Width = 1920;
    private const int Height = 1080;
    private const int Rounds = 24;
    private const int TailRounds = 6;

    public static int Run()
    {
        var photo = TestCorpus.Build(TestCorpusProfile.PhotoLike, Width, Height, 0xBEEF);
        var noise = TestCorpus.Build(TestCorpusProfile.WhiteNoise, Width, Height, 0xBEEF);
        var photoInflated = new byte[photo.Length];
        var noiseInflated = new byte[noise.Length];

        var photoAdaptive = CompressAdaptive(photo, out var photoAdaptiveLength);
        var photoBclBuffer = new byte[photo.Length + photo.Length / 100 + 1024];
        CompressBclInto(photo, photoBclBuffer, CompressionLevel.Optimal, out var photoBclLength);
        var photoBcl = photoBclBuffer.AsSpan(0, photoBclLength).ToArray();
        var photoSpanBuffer = new byte[photo.Length + photo.Length / 100 + 1024];
        CompressBclSpanInto(photo, photoSpanBuffer, out var photoSpanLength);
        var photoSpan = photoSpanBuffer.AsSpan(0, photoSpanLength).ToArray();
        var noiseAdaptive = CompressAdaptive(noise, out var noiseAdaptiveLength);
        var noiseBclBuffer = new byte[noise.Length + noise.Length / 100 + 1024];
        CompressBclInto(noise, noiseBclBuffer, CompressionLevel.Optimal, out var noiseBclLength);
        var noiseBcl = noiseBclBuffer.AsSpan(0, noiseBclLength).ToArray();

        var photoDirectOk = InflateDirect(photoAdaptive, photoInflated);
        var photoStreamOk = InflateStream(photoAdaptive, photoInflated);
        var noiseDirectOk = InflateDirect(noiseAdaptive, noiseInflated);
        var noiseStreamOk = InflateStream(noiseAdaptive, noiseInflated);

        var report = new
        {
            probe = "zlib-overhead",
            framework = RuntimeInformation.FrameworkDescription,
            processArchitecture = RuntimeInformation.ProcessArchitecture.ToString(),
            processorCount = Environment.ProcessorCount,
            rounds = Rounds,
            tailRounds = TailRounds,
            deflate = new
            {
                compressible = MeasurePair(
                    "adaptive-vs-bcl-optimal",
                    () => CompressAdaptiveTimed(photo),
                    () => CompressBclInto(photo, photoBclBuffer, CompressionLevel.Optimal, out _),
                    Hash(photoAdaptive, photoAdaptiveLength),
                    Hash(photoBcl, photoBclLength)),
                incompressible = MeasurePair(
                    "adaptive-vs-bcl-optimal",
                    () => CompressAdaptiveTimed(noise),
                    () => CompressBclInto(noise, noiseBclBuffer, CompressionLevel.Optimal, out _),
                    Hash(noiseAdaptive, noiseAdaptiveLength),
                    Hash(noiseBcl, noiseBclLength)),
                spanEncoder = MeasurePair(
                    "stream-vs-span-encoder",
                    () => CompressBclInto(photo, photoBclBuffer, CompressionLevel.Optimal, out _),
                    () => CompressBclSpanInto(photo, photoSpanBuffer, out _),
                    Hash(photoBcl, photoBclLength),
                    Hash(photoSpan, photoSpanLength)),
            },
            inflate = new
            {
                compressible = MeasurePair(
                    "span-decoder-vs-stream-wrapper",
                    () => InflateDirect(photoAdaptive, photoInflated),
                    () => InflateStream(photoAdaptive, photoInflated),
                    Hash(photoInflated),
                    Hash(photoInflated)),
                incompressible = MeasurePair(
                    "span-decoder-vs-stream-wrapper",
                    () => InflateDirect(noiseAdaptive, noiseInflated),
                    () => InflateStream(noiseAdaptive, noiseInflated),
                    Hash(noiseInflated),
                    Hash(noiseInflated)),
            },
            correctness = new
            {
                photoAdaptiveLength,
                photoBclLength,
                photoProductsEqual = Hash(photoAdaptive, photoAdaptiveLength) == Hash(photoBcl, photoBclLength),
                photoSpanLength,
                photoProductsEqualSpan = Hash(photoBcl, photoBclLength) == Hash(photoSpan, photoSpanLength),
                noiseAdaptiveLength,
                noiseBclLength,
                photoDirectOk,
                photoStreamOk,
                noiseDirectOk,
                noiseStreamOk,
                photoInflatedEqualsRaw = Hash(photoInflated) == Hash(photo),
                noiseInflatedEqualsRaw = Hash(noiseInflated) == Hash(noise),
            },
        };

        Console.WriteLine(JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        return report.correctness.photoDirectOk && report.correctness.photoStreamOk &&
               report.correctness.noiseDirectOk && report.correctness.noiseStreamOk &&
               report.correctness.photoInflatedEqualsRaw && report.correctness.noiseInflatedEqualsRaw ? 0 : 1;
    }

    private static PairResult MeasurePair(string name, Action a, Action b, string hashA, string hashB)
    {
        for (var i = 0; i < 3; i++)
        {
            a();
            b();
        }

        var aTimes = new double[Rounds];
        var bTimes = new double[Rounds];
        var aAllocations = new long[Rounds];
        var bAllocations = new long[Rounds];
        for (var round = 0; round < Rounds; round++)
        {
            var aFirst = round % 4 == 0 || round % 4 == 3;
            if (aFirst)
            {
                (aTimes[round], aAllocations[round]) = MeasureOne(a);
                (bTimes[round], bAllocations[round]) = MeasureOne(b);
            }
            else
            {
                (bTimes[round], bAllocations[round]) = MeasureOne(b);
                (aTimes[round], aAllocations[round]) = MeasureOne(a);
            }
        }

        var aTail = Tail(aTimes);
        var bTail = Tail(bTimes);
        var aMedian = Median(aTail);
        var bMedian = Median(bTail);
        var noise = Math.Max(0.02, Math.Max(HalfRange(aTail) / aMedian, HalfRange(bTail) / bMedian));
        return new PairResult(
            name,
            aMedian,
            bMedian,
            bMedian / aMedian,
            noise,
            Median(aAllocations),
            Median(bAllocations),
            hashA,
            hashB,
            hashA == hashB);
    }

    private static (double Milliseconds, long AllocatedBytes) MeasureOne(Action action)
    {
        var before = GC.GetAllocatedBytesForCurrentThread();
        var watch = Stopwatch.StartNew();
        action();
        watch.Stop();
        return (watch.Elapsed.TotalMilliseconds, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    private static byte[] CompressAdaptive(ReadOnlySpan<byte> raw, out int length)
    {
        var buffer = ZlibCompressor.Compress(raw, out length);
        try
        {
            return buffer.AsSpan(0, length).ToArray();
        }
        finally
        {
            BufferPool.Return(buffer);
        }
    }

    private static void CompressAdaptiveTimed(ReadOnlySpan<byte> raw)
    {
        var buffer = ZlibCompressor.Compress(raw, out _);
        BufferPool.Return(buffer);
    }

    private static void CompressBclInto(ReadOnlySpan<byte> raw, byte[] buffer, CompressionLevel level, out int length)
    {
        using var output = new MemoryStream(buffer, writable: true);
        using (var zlib = new ZLibStream(output, level, leaveOpen: true))
        {
            zlib.Write(raw);
        }

        length = (int)output.Position;
    }

    private static void CompressBclSpanInto(ReadOnlySpan<byte> raw, byte[] buffer, out int length)
    {
        if (!ZLibEncoder.TryCompress(raw, buffer, out length, quality: 9))
        {
            throw new InvalidOperationException("跨度压缩目标容量不足。");
        }
    }

    private static bool InflateDirect(ReadOnlySpan<byte> compressed, Span<byte> destination)
    {
        try
        {
            using var decoder = new ZLibDecoder();
            var input = compressed;
            var output = destination;
            while (!input.IsEmpty)
            {
                var status = decoder.Decompress(input, output, out var consumed, out var written);
                input = input[consumed..];
                output = output[written..];
                if (status == OperationStatus.Done) return true;
                if (status == OperationStatus.InvalidData) return false;
                if (status == OperationStatus.DestinationTooSmall) return false;
            }

            return false;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    private static bool InflateStream(byte[] compressed, Span<byte> destination)
    {
        try
        {
            using var input = new MemoryStream(compressed, writable: false);
            using var zlib = new ZLibStream(input, CompressionMode.Decompress);
            Span<byte> buffer = stackalloc byte[64 * 1024];
            var total = 0;
            int read;
            while ((read = zlib.Read(buffer)) > 0)
            {
                if (total + read > destination.Length) return false;
                buffer[..read].CopyTo(destination.Slice(total));
                total += read;
            }

            return total == destination.Length;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    private static double[] Tail(double[] values)
    {
        var sorted = (double[])values.Clone();
        Array.Sort(sorted);
        return sorted[^TailRounds..];
    }

    private static double Median(double[] values)
    {
        var sorted = (double[])values.Clone();
        Array.Sort(sorted);
        var middle = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    }

    private static long Median(long[] values)
    {
        var sorted = (long[])values.Clone();
        Array.Sort(sorted);
        var middle = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    }

    private static double HalfRange(double[] values) => (values[^1] - values[0]) / 2;

    private static string Hash(ReadOnlySpan<byte> data) => Convert.ToHexString(SHA256.HashData(data));

    private static string Hash(ReadOnlySpan<byte> data, int length) => Hash(data[..length]);

    private sealed record PairResult(
        string Name,
        double AMedianMs,
        double BMedianMs,
        double BOverA,
        double NoiseBand,
        long AAllocatedBytes,
        long BAllocatedBytes,
        string HashA,
        string HashB,
        bool ProductsEqual);
}
