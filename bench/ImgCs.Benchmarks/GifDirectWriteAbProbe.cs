// GIF LZW walk 链直达写的同进程 A/B（BL-100 技术迁移到 GIF）。
//
// 背景：GIF dec 判定语料已漂到 UiLowEntropy（低熵→长链），其 LZW 段 链回溯 27.8% + 写出 21.0%。
// BL-98 当年因判定语料是 WhiteNoise（链长 1.43）证伪直达写；BL-100 同技术（lengths 表 + 倒写
// 省 stack 中转）在 TIFF-lzw 长链语料上翻盘。本探针在长链的 UiLowEntropy 上复测。
// 形态 A（基线）：walk 入 stack + 逆拷贝（DirectWriteEnabled = false）。
// 形态 B（候选）：lengths 表预算位置，一趟倒写省 stack 中转（DirectWriteEnabled = true）。
//
// 同进程 ABBA 交替 24 轮取末 6 轮中位（ADR-004 第 7 条）；两侧产物逐字节一致是前置条件。
// 用法：--kernel gif-directwrite-ab <GIF 流目录>
using System.Diagnostics;
using ImgCs.Codecs.Gif;

namespace ImgCs.Benchmarks;

internal static class GifDirectWriteAbProbe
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

            LzwDecoder.DirectWriteEnabled = false;
            if (!ImgCs.ImageCodec.TryDecodeInto(stream, destination, stride, out _, out var errA))
            {
                Console.WriteLine($"GIF-{profile}: 基线解码失败 {errA}");
                return 1;
            }
            destination.AsSpan().CopyTo(reference);

            LzwDecoder.DirectWriteEnabled = true;
            if (!ImgCs.ImageCodec.TryDecodeInto(stream, destination, stride, out _, out _))
            {
                Console.WriteLine($"GIF-{profile}: 直达写解码失败");
                return 1;
            }
            var mismatch = !destination.AsSpan().SequenceEqual(reference);

            var baseSamples = new List<double>();
            var dwSamples = new List<double>();
            for (var i = 0; i < rounds; i++)
            {
                var dwFirst = (i & 1) == 1;
                if (!dwFirst)
                {
                    LzwDecoder.DirectWriteEnabled = false;
                    var watch = Stopwatch.StartNew();
                    ImgCs.ImageCodec.TryDecodeInto(stream, destination, stride, out _, out _);
                    watch.Stop();
                    if (i >= rounds - tail) baseSamples.Add(watch.Elapsed.TotalMilliseconds);

                    LzwDecoder.DirectWriteEnabled = true;
                    watch.Restart();
                    ImgCs.ImageCodec.TryDecodeInto(stream, destination, stride, out _, out _);
                    watch.Stop();
                    if (i >= rounds - tail) dwSamples.Add(watch.Elapsed.TotalMilliseconds);
                }
                else
                {
                    LzwDecoder.DirectWriteEnabled = true;
                    var watch = Stopwatch.StartNew();
                    ImgCs.ImageCodec.TryDecodeInto(stream, destination, stride, out _, out _);
                    watch.Stop();
                    if (i >= rounds - tail) dwSamples.Add(watch.Elapsed.TotalMilliseconds);

                    LzwDecoder.DirectWriteEnabled = false;
                    watch.Restart();
                    ImgCs.ImageCodec.TryDecodeInto(stream, destination, stride, out _, out _);
                    watch.Stop();
                    if (i >= rounds - tail) baseSamples.Add(watch.Elapsed.TotalMilliseconds);
                }
            }

            LzwDecoder.DirectWriteEnabled = false;

            var b = Median(baseSamples);
            var g = Median(dwSamples);
            Console.WriteLine($"GIF {profile,-14} stack {b,7:F2} | 直达写 {g,7:F2} ({b / g:F3}×){(mismatch ? "  产物不一致!!" : string.Empty)}");
        }

        return 0;
    }

    private static double Median(List<double> values)
    {
        values.Sort();
        return values[values.Count / 2];
    }
}
