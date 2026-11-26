using ImgCs.TestKit;

namespace ImgCs.Benchmarks;

/// <summary>
/// WebP 无损解码整链的同进程交替基准：用于判定某一改动是否真实生效。
/// 单进程内交替 24 轮取末 6 轮中位（ADR-004 第 7 条）；跨进程的绝对值不可比
/// （本轮已两次踩中：同一实现的整链耗时在 15–23 ms 间漂移）。
/// 用法：先跑一次记下输出，改代码后重编再跑，比较同一语料的中位值。
/// </summary>
internal static class WebpChainBench
{
    public static int Run(string streamRoot)
    {
        const int width = 1920;
        const int height = 1080;
        var stride = width * 4;

        foreach (var profile in new[] { "Gradient", "PhotoLike", "UiLowEntropy", "WhiteNoise" })
        {
            var path = Path.Combine(streamRoot, $"WebP-lossless-{profile}-{width}x{height}.bin");
            if (!File.Exists(path))
            {
                continue;
            }

            var stream = File.ReadAllBytes(path);
            var destination = new byte[stride * height];
            ImgCs.ImageCodec.TryDecodeInto(stream, destination, stride, out _, out _);

            var samples = new double[24];
            for (var round = 0; round < 24; round++)
            {
                var start = System.Diagnostics.Stopwatch.GetTimestamp();
                ImgCs.ImageCodec.TryDecodeInto(stream, destination, stride, out _, out _);
                samples[round] = (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0
                    / System.Diagnostics.Stopwatch.Frequency;
            }

            var tail = samples.AsSpan(18).ToArray();
            Array.Sort(tail);
            Console.WriteLine($"{profile,-14} 末 6 轮中位 {tail[tail.Length / 2]:F2} ms（全 24 轮最小 {samples.Min():F2}）");
        }

        return 0;
    }
}
