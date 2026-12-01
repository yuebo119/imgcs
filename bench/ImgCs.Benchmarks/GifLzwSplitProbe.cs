// GIF LZW 段子拆分归因（2026-11-28）。
//
// 目的：GIF 解码是判定批里比值贴 1.00 的解码落后键（1.066–1.098），LZW 段占 63%。
// 在提「多符号链回溯交错」这类软件流水线候选前，先拆开 LZW 段内部，确认链回溯
// （walk = prefix[walk] 的依赖 load 链）的占比。插桩经生产开关门控，归因跑一次。
//
// 用法：--kernel gif-lzw-split <GIF 流路径>
using System.Diagnostics;
using ImgCs.Codecs.Gif;

namespace ImgCs.Benchmarks;

internal static class GifLzwSplitProbe
{
    public static int Run(string? streamPath)
    {
        if (streamPath is null || !File.Exists(streamPath))
        {
            Console.WriteLine("用法：--kernel gif-lzw-split <GIF 流路径>");
            return 1;
        }

        const int width = 1920;
        const int height = 1080;
        var stream = File.ReadAllBytes(streamPath);
        var destination = new byte[width * height * 4];

        // 热态 24 轮取末 6 轮中位（不开插桩）
        var totals = new List<double>();
        for (var round = 0; round < 24; round++)
        {
            var watch = Stopwatch.StartNew();
            if (!ImgCs.ImageCodec.TryDecodeInto(stream, destination, width * 4, out _, out var err, DecodeOptions.Default))
            {
                Console.WriteLine($"解码失败：{err}");
                return 1;
            }
            watch.Stop();
            if (round >= 18) totals.Add(watch.Elapsed.TotalMilliseconds);
        }

        // 归因：开插桩跑一次
        LzwDecoder.ProfileSplit = true;
        LzwDecoder.LastLzwSplit = default;
        if (!ImgCs.ImageCodec.TryDecodeInto(stream, destination, width * 4, out _, out _, DecodeOptions.Default))
        {
            Console.WriteLine("插桩解码失败");
            return 1;
        }
        LzwDecoder.ProfileSplit = false;
        var s = LzwDecoder.LastLzwSplit;
        var sum = s.BitsMs + s.WalkMs + s.WriteMs + s.DictMs;

        totals.Sort();
        var total = totals[totals.Count / 2];
        Console.WriteLine(
            $"{Path.GetFileName(streamPath),-36} 热态 {total,6:F2} ms | 位读取 {s.BitsMs,6:F2}（{s.BitsMs * 100 / sum,4:F1}%）| "
            + $"链回溯 {s.WalkMs,6:F2}（{s.WalkMs * 100 / sum,4:F1}%）| 写出 {s.WriteMs,6:F2}（{s.WriteMs * 100 / sum,4:F1}%）| "
            + $"字典与分支 {s.DictMs,6:F2}（{s.DictMs * 100 / sum,4:F1}%）| 四段和 {sum,7:F2}");

        return 0;
    }
}
