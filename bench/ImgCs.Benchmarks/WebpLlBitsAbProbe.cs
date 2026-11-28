// VP8L 位读取 bulk 化的同进程 A/B（2026-11-29）。
//
// 目的：WebP-lossless dec 是判定批 >1 的解码落后键（1.217），判定语料 UiLowEntropy 的
// 熵段符号读取占 61.4%（串行哈夫曼，BL-83），其位读取为 64 位缓冲逐字节拼装。
// 形态 A（基线）：逐字节（Vp8lBitReader.BulkBitsEnabled = false）。
// 形态 B（生产）：8 字节整块读（BulkBitsEnabled = true，默认；VP8L 码流无字节填充）。
//
// 同进程交替 24 轮取末 6 轮中位（ADR-004 第 7 条）；两侧产物逐字节一致是前置条件。
// 用法：--kernel webp-ll-bits-ab <WebP 流目录>
using System.Diagnostics;
using ImgCs.Codecs.Webp;

namespace ImgCs.Benchmarks;

internal static class WebpLlBitsAbProbe
{
    public static int Run(string streamRoot)
    {
        const int width = 1920;
        const int height = 1080;
        const int rounds = 24;
        const int tail = 6;
        var stride = width * 4;

        foreach (var profile in new[] { "UiLowEntropy", "PhotoLike", "Gradient", "TextLike", "WhiteNoise" })
        {
            var path = Path.Combine(streamRoot, $"WebP-lossless-{profile}-{width}x{height}.bin");
            if (!File.Exists(path))
            {
                continue;
            }

            var stream = File.ReadAllBytes(path);
            var destination = new byte[stride * height];
            var reference = new byte[stride * height];

            Vp8lBitReader.BulkBitsEnabled = false;
            if (!ImgCs.ImageCodec.TryDecodeInto(stream, destination, stride, out _, out var errA))
            {
                Console.WriteLine($"WebP-lossless-{profile}: 基线解码失败 {errA}");
                return 1;
            }
            destination.AsSpan().CopyTo(reference);

            Vp8lBitReader.BulkBitsEnabled = true;
            if (!ImgCs.ImageCodec.TryDecodeInto(stream, destination, stride, out _, out _))
            {
                Console.WriteLine($"WebP-lossless-{profile}: 生产解码失败");
                return 1;
            }
            var mismatch = !destination.AsSpan().SequenceEqual(reference);

            var baseSamples = new List<double>();
            var bulkSamples = new List<double>();
            for (var i = 0; i < rounds; i++)
            {
                Vp8lBitReader.BulkBitsEnabled = false;
                var watch = Stopwatch.StartNew();
                if (!ImgCs.ImageCodec.TryDecodeInto(stream, destination, stride, out _, out _)) { Console.WriteLine("基线解码失败"); return 1; }
                watch.Stop();
                if (i >= rounds - tail) baseSamples.Add(watch.Elapsed.TotalMilliseconds);

                Vp8lBitReader.BulkBitsEnabled = true;
                watch.Restart();
                if (!ImgCs.ImageCodec.TryDecodeInto(stream, destination, stride, out _, out _)) { Console.WriteLine("生产解码失败"); return 1; }
                watch.Stop();
                if (i >= rounds - tail) bulkSamples.Add(watch.Elapsed.TotalMilliseconds);
            }

            Vp8lBitReader.BulkBitsEnabled = true;

            var b = Median(baseSamples);
            var g = Median(bulkSamples);
            Console.WriteLine($"WebP-lossless {profile,-14} 逐字节 {b,7:F2} | bulk {g,7:F2} ({b / g:F3}×){(mismatch ? "  产物不一致!!" : string.Empty)}");
        }

        return 0;
    }

    private static double Median(List<double> values)
    {
        values.Sort();
        return values[values.Count / 2];
    }
}
