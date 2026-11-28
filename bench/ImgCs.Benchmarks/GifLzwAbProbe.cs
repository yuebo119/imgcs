// GIF LZW 位读取 bulk 化的同进程 A/B（2026-11-29）。
//
// 目的：GIF 解码是判定批里最贴 1.00 的解码落后键（1.095），LZW 段占 63%。
// 形态 A（基线）：逐字节拼装位缓冲（BulkBitsEnabled = false）。
// 形态 B（生产）：4 字节整块读（BulkBitsEnabled = true，默认；GIF 码流无字节填充）。
// 同轮附带：诊断开关 ProfileSplit 从每符号 6 次静态读改为每解码一次本地读（两侧同生效，
// 其收益由判定批体现，A/B 只分离 bulk 项）。
//
// 同进程交替 24 轮取末 6 轮中位（ADR-004 第 7 条）；两侧产物逐字节一致是前置条件。
// 用法：--kernel gif-lzw-ab <GIF 流目录>
using System.Diagnostics;
using ImgCs.Codecs.Gif;

namespace ImgCs.Benchmarks;

internal static class GifLzwAbProbe
{
    public static int Run(string streamRoot)
    {
        const int width = 1920;
        const int height = 1080;
        const int rounds = 24;
        const int tail = 6;
        var stride = width * 4;

        foreach (var profile in new[] { "WhiteNoise", "PhotoLike", "UiLowEntropy", "Gradient", "TextLike" })
        {
            var path = Path.Combine(streamRoot, $"GIF-{profile}-{width}x{height}.bin");
            if (!File.Exists(path))
            {
                continue;
            }

            var stream = File.ReadAllBytes(path);
            var destination = new byte[stride * height];
            var reference = new byte[stride * height];

            LzwDecoder.BulkBitsEnabled = false;
            if (!ImgCs.ImageCodec.TryDecodeInto(stream, destination, stride, out _, out var errA))
            {
                Console.WriteLine($"GIF-{profile}: 基线解码失败 {errA}");
                return 1;
            }
            destination.AsSpan().CopyTo(reference);

            LzwDecoder.BulkBitsEnabled = true;
            if (!ImgCs.ImageCodec.TryDecodeInto(stream, destination, stride, out _, out _))
            {
                Console.WriteLine($"GIF-{profile}: 生产解码失败");
                return 1;
            }
            var mismatch = !destination.AsSpan().SequenceEqual(reference);

            var baseSamples = new List<double>();
            var bulkSamples = new List<double>();
            for (var i = 0; i < rounds; i++)
            {
                LzwDecoder.BulkBitsEnabled = false;
                var watch = Stopwatch.StartNew();
                if (!ImgCs.ImageCodec.TryDecodeInto(stream, destination, stride, out _, out _)) { Console.WriteLine("基线解码失败"); return 1; }
                watch.Stop();
                if (i >= rounds - tail) baseSamples.Add(watch.Elapsed.TotalMilliseconds);

                LzwDecoder.BulkBitsEnabled = true;
                watch.Restart();
                if (!ImgCs.ImageCodec.TryDecodeInto(stream, destination, stride, out _, out _)) { Console.WriteLine("生产解码失败"); return 1; }
                watch.Stop();
                if (i >= rounds - tail) bulkSamples.Add(watch.Elapsed.TotalMilliseconds);
            }

            LzwDecoder.BulkBitsEnabled = true;

            var b = Median(baseSamples);
            var g = Median(bulkSamples);
            Console.WriteLine($"GIF {profile,-14} 逐字节 {b,7:F2} | bulk {g,7:F2} ({b / g:F3}×){(mismatch ? "  产物不一致!!" : string.Empty)}");
        }

        return 0;
    }

    private static double Median(List<double> values)
    {
        values.Sort();
        return values[values.Count / 2];
    }
}
