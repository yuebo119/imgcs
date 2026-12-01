// JPEG 熵解码寄存器驻留 AC 解码的同进程 A/B：现实现（每符号跨 ref-struct 调用）对
// 寄存器驻留 inline 版（AcInlineEnabled，缓冲/位计数提升为局部变量驻留寄存器 + 快表未命中
// 从长度 10 起的 skip-9 慢路径）。两者均在 bulk refill 之上。
//
// 背景：目标明确要求「全部寄存器优化/寄存器驻留」；JitDisasm（第九十四轮）显示每系数 ref-struct
// 字段在调用边界反复 spill/reload，且 9 位快表只覆盖 14.2% 码字（85.8% 走逐位慢路径）。本探针直接
// 测量寄存器驻留能否消除这些开销。BL-106（调用减半无增益）只隐含证伪，未直接测本形态。
//
// 同进程交替 24 轮取末 6 轮中位（ADR-004 第 7 条）；两侧产物逐字节一致是前置条件。
// 用法：--kernel jpeg-table-ab <JPEG 流目录>
using System.Diagnostics;
using ImgCs.Core.Huffman;

namespace ImgCs.Benchmarks;

internal static class JpegTableAbProbe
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

                // 前置条件：inline 关（现实现）留底，inline 开逐字节一致
                JpegHuffmanTable.AcInlineEnabled = false;
                if (!ImgCs.ImageCodec.TryDecodeInto(stream, destination, stride, out _, out var errA, DecodeOptions.Default))
                {
                    Console.WriteLine($"{key}-{profile}: 基线解码失败 {errA}");
                    return 1;
                }
                destination.AsSpan().CopyTo(reference);

                JpegHuffmanTable.AcInlineEnabled = true;
                if (!ImgCs.ImageCodec.TryDecodeInto(stream, destination, stride, out _, out _, DecodeOptions.Default))
                {
                    Console.WriteLine($"{key}-{profile}: inline 解码失败");
                    return 1;
                }
                var mismatch = !destination.AsSpan().SequenceEqual(reference);

                var baseSamples = new List<double>();
                var inlineSamples = new List<double>();
                for (var i = 0; i < rounds; i++)
                {
                    var inlineFirst = (i & 1) == 1;
                    if (!inlineFirst)
                    {
                        JpegHuffmanTable.AcInlineEnabled = false;
                        var watch = Stopwatch.StartNew();
                        ImgCs.ImageCodec.TryDecodeInto(stream, destination, stride, out _, out _, DecodeOptions.Default);
                        watch.Stop();
                        if (i >= rounds - tail) baseSamples.Add(watch.Elapsed.TotalMilliseconds);

                        JpegHuffmanTable.AcInlineEnabled = true;
                        watch.Restart();
                        ImgCs.ImageCodec.TryDecodeInto(stream, destination, stride, out _, out _, DecodeOptions.Default);
                        watch.Stop();
                        if (i >= rounds - tail) inlineSamples.Add(watch.Elapsed.TotalMilliseconds);
                    }
                    else
                    {
                        JpegHuffmanTable.AcInlineEnabled = true;
                        var watch = Stopwatch.StartNew();
                        ImgCs.ImageCodec.TryDecodeInto(stream, destination, stride, out _, out _, DecodeOptions.Default);
                        watch.Stop();
                        if (i >= rounds - tail) inlineSamples.Add(watch.Elapsed.TotalMilliseconds);

                        JpegHuffmanTable.AcInlineEnabled = false;
                        watch.Restart();
                        ImgCs.ImageCodec.TryDecodeInto(stream, destination, stride, out _, out _, DecodeOptions.Default);
                        watch.Stop();
                        if (i >= rounds - tail) baseSamples.Add(watch.Elapsed.TotalMilliseconds);
                    }
                }

                JpegHuffmanTable.AcInlineEnabled = false;

                var b = Median(baseSamples);
                var g = Median(inlineSamples);
                Console.WriteLine($"{key,-18} {profile,-14} 现实现 {b,7:F2} | inline {g,7:F2} ({b / g:F3}×){(mismatch ? "  产物不一致!!" : string.Empty)}");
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
