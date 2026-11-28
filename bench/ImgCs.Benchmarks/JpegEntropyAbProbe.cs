// JPEG 熵解码 bulk refill 的同进程 A/B（2026-11-29 落地优化的唯一 A/B 入口）。
//
// 目的：bulk refill（无 0xFF 的 8 字节块一次入缓冲，SWAR 检测）是 2026-11-29 /goal 轮落地的
// 熵段优化（BL-107），攻击逐字节 refill 在串行链上的成本。本探针对照：
// 形态 A（基线）：逐字节 refill（BulkRefillEnabled = false）。
// 形态 B（生产）：bulk refill（BulkRefillEnabled = true，默认）。
//
// 同进程交替 24 轮取末 6 轮中位（ADR-004 第 7 条）；两侧产物逐字节一致是前置条件。
// 2026-11-29 实测（1920×1080 判定流）：444 WhiteNoise 1.210× / UiLow 1.205× / PhotoLike 1.096× /
// TextLike 1.027× / Gradient 0.987×；baseline WhiteNoise 1.205× / UiLow 1.209× / PhotoLike 1.072× /
// TextLike 1.028× / Gradient 0.965×。判定最差语料（WhiteNoise/UiLowEntropy）+20%，Gradient -1.3~-3.5%。
// 同轮证伪的融合路径（符号+幅度位单次 25 位窥视）在 bulk 之上无增益（1.142–1.150 对 1.205–1.210），
// 已删生产路径，登记 BL-106。
// 用法：--kernel jpeg-entropy-ab <JPEG 流目录>
using System.Diagnostics;
using ImgCs.Codecs.Jpeg;
using ImgCs.Core;

namespace ImgCs.Benchmarks;

internal static class JpegEntropyAbProbe
{
    public static int Run(string streamRoot)
    {
        const int width = 1920;
        const int height = 1080;
        const int rounds = 24;
        const int tail = 6;
        var stride = width * 4;

        foreach (var key in new[] { "JPEG-baseline-444", "JPEG-baseline", "JPEG-progressive" })
        {
            foreach (var profile in new[] { "WhiteNoise", "PhotoLike", "UiLowEntropy", "Gradient", "TextLike" })
            {
                var path = Path.Combine(streamRoot, $"{key}-{profile}-{width}x{height}.bin");
                if (!File.Exists(path))
                {
                    continue;
                }

                var stream = File.ReadAllBytes(path);
                var destination = new byte[stride * height];
                var reference = new byte[stride * height];

                // 前置条件：bulk 关（基线）留底，bulk 开（生产）逐字节一致
                EntropyBitReader.BulkRefillEnabled = false;
                if (!ImgCs.ImageCodec.TryDecodeInto(stream, destination, stride, out _, out var errA))
                {
                    Console.WriteLine($"{key}-{profile}: 基线解码失败 {errA}");
                    return 1;
                }
                destination.AsSpan().CopyTo(reference);

                EntropyBitReader.BulkRefillEnabled = true;
                if (!ImgCs.ImageCodec.TryDecodeInto(stream, destination, stride, out _, out _))
                {
                    Console.WriteLine($"{key}-{profile}: 生产解码失败");
                    return 1;
                }
                var mismatch = !destination.AsSpan().SequenceEqual(reference);

                var baseSamples = new List<double>();
                var bulkSamples = new List<double>();
                for (var i = 0; i < rounds; i++)
                {
                    // ABBA 反平衡：偶数轮 A 先 B 后，奇数轮 B 先 A 后，消除顺序效应（同文件连续解码的缓存预热偏差）
                    var bulkFirst = (i & 1) == 1;
                    if (!bulkFirst)
                    {
                        EntropyBitReader.BulkRefillEnabled = false;
                        var watch = Stopwatch.StartNew();
                        if (!ImgCs.ImageCodec.TryDecodeInto(stream, destination, stride, out _, out _)) { Console.WriteLine("基线解码失败"); return 1; }
                        watch.Stop();
                        if (i >= rounds - tail) baseSamples.Add(watch.Elapsed.TotalMilliseconds);

                        EntropyBitReader.BulkRefillEnabled = true;
                        watch.Restart();
                        if (!ImgCs.ImageCodec.TryDecodeInto(stream, destination, stride, out _, out _)) { Console.WriteLine("生产解码失败"); return 1; }
                        watch.Stop();
                        if (i >= rounds - tail) bulkSamples.Add(watch.Elapsed.TotalMilliseconds);
                    }
                    else
                    {
                        EntropyBitReader.BulkRefillEnabled = true;
                        var watch = Stopwatch.StartNew();
                        if (!ImgCs.ImageCodec.TryDecodeInto(stream, destination, stride, out _, out _)) { Console.WriteLine("生产解码失败"); return 1; }
                        watch.Stop();
                        if (i >= rounds - tail) bulkSamples.Add(watch.Elapsed.TotalMilliseconds);

                        EntropyBitReader.BulkRefillEnabled = false;
                        watch.Restart();
                        if (!ImgCs.ImageCodec.TryDecodeInto(stream, destination, stride, out _, out _)) { Console.WriteLine("基线解码失败"); return 1; }
                        watch.Stop();
                        if (i >= rounds - tail) baseSamples.Add(watch.Elapsed.TotalMilliseconds);
                    }
                }

                EntropyBitReader.BulkRefillEnabled = true;

                var b = Median(baseSamples);
                var g = Median(bulkSamples);
                Console.WriteLine($"{key,-18} {profile,-14} 逐字节 {b,7:F2} | bulk {g,7:F2} ({b / g:F3}×){(mismatch ? "  产物不一致!!" : string.Empty)}");
            }
        }

        return 0;
    }

    private static double Median(List<double> values)
    {
        values.Sort();
        return values[values.Count / 2];
    }
}
