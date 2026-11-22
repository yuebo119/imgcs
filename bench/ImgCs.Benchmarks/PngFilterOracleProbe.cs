// 判定口径定位：反滤波在两侧成本中占多少（2026-11-22）。
//
// 目的：本库 PNG 解码稳态 23.45 ms 里反滤波占 18.55（79%），而对照侧整条链路只要 6.59 ms。
// 若对照侧的反滤波同样昂贵，它的其余部分必然更慢，反过来不成立时说明差距集中在反滤波。
// 做法（合规黑盒）：用对照侧公开 API 把同一张白噪图分别按「全 None」与「全 Paeth」编码，
// 两侧分别解码，比较两种流的耗时差——差值即该侧反滤波的边际成本。
//
// 用法：--kernel png-filter-oracle
using System.Diagnostics;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.PixelFormats;
using ImgCs.TestKit;

namespace ImgCs.Benchmarks;

internal static class PngFilterOracleProbe
{
    /// <summary>Load 后触碰像素的额外耗时：显著大于 0 说明对照侧是惰性解码。</summary>
    private static double LazyGapMs;

    public static int Run()
    {
        const int width = 1920;
        const int height = 1080;
        var rgba = TestCorpus.Build(TestCorpusProfile.WhiteNoise, width, height, 0xBEEF);

        var streams = new List<(string Label, byte[] Bytes)>();
        foreach (var (label, method) in new[]
                 {
                     ("None(类型0)", PngFilterMethod.None),
                     ("Paeth(类型4)", PngFilterMethod.Paeth),
                 })
        {
            using var image = Image.LoadPixelData<Rgba32>(rgba, width, height);
            using var stream = new MemoryStream();
            image.Save(stream, new PngEncoder { FilterMethod = method });
            streams.Add((label, stream.ToArray()));
        }

        var destination = new byte[width * height * 4];
        foreach (var (label, bytes) in streams)
        {
            var refMs = MeasureRef(bytes, width, height);
            var ourMs = MeasureOurs(bytes, destination, width);
            var phases = ImgCs.Codecs.Png.PngDecoder.LastPhaseMs;
            Console.WriteLine($"{label,-13} 流 {bytes.Length,8} B | 对照 {refMs,6:F2} ms | 本库 {ourMs,6:F2} ms | 比值 {ourMs / refMs,5:F2}x");
            Console.WriteLine($"              段: 解析 {phases.ParseMs,5:F2}（CRC {ImgCs.Codecs.Png.PngParser.LastCrcMs,5:F2}）| inflate {phases.InflateMs,5:F2} | 反滤波 {phases.UnfilterMs,5:F2} | 其余 {ourMs - phases.ParseMs - phases.InflateMs - phases.UnfilterMs,5:F2}");
        }

        // 差值即各侧反滤波的边际成本（同机同进程，两种流只差滤波类型）
        if (streams.Count == 2)
        {
            var refDelta = MeasureRef(streams[1].Bytes, width, height) - MeasureRef(streams[0].Bytes, width, height);
            var ourDelta = MeasureOurs(streams[1].Bytes, destination, width) - MeasureOurs(streams[0].Bytes, destination, width);
            Console.WriteLine($"反滤波边际 | 对照 {refDelta,6:F2} ms | 本库 {ourDelta,6:F2} ms");
            Console.WriteLine($"惰性解码检查 | 对照 Load 后触碰像素额外 {LazyGapMs:F2} ms（接近 0 = 非惰性）");
        }

        return 0;
    }

    private static double MeasureRef(byte[] stream, int width, int height)
    {
        var best = double.MaxValue;
        var bestTouched = double.MaxValue;
        for (var i = 0; i < 24; i++)
        {
            var watch = Stopwatch.StartNew();
            using var image = Image.Load<Rgba32>(stream);
            watch.Stop();
            if (image.Width != width || image.Height != height) return double.NaN;
            var loadMs = watch.Elapsed.TotalMilliseconds;

            // 触碰首尾像素：若 Load 是惰性解码，这一步才会真正解码，两次读数会分叉。
            var watch2 = Stopwatch.StartNew();
            var touch = image[0, 0].R ^ image[width - 1, height - 1].G ^ image[width / 2, height / 2].B;
            watch2.Stop();
            GC.KeepAlive(touch);
            var totalMs = loadMs + watch2.Elapsed.TotalMilliseconds;

            if (i >= 18)
            {
                if (loadMs < best) best = loadMs;
                if (totalMs < bestTouched) bestTouched = totalMs;
            }
        }

        LazyGapMs = bestTouched - best;
        return best;
    }

    private static double MeasureOurs(byte[] stream, byte[] destination, int width)
    {
        var best = double.MaxValue;
        for (var i = 0; i < 24; i++)
        {
            var watch = Stopwatch.StartNew();
            ImgCs.ImageCodec.TryDecodeInto(stream, destination, width * 4, out _, out _);
            watch.Stop();
            if (i >= 18 && watch.Elapsed.TotalMilliseconds < best) best = watch.Elapsed.TotalMilliseconds;
        }

        return best;
    }
}