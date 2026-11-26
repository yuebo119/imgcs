using ImgCs.Codecs.Jpeg;

namespace ImgCs.Benchmarks;

/// <summary>
/// JPEG 熵解码表形态的同进程 A/B：9 位快表（生产）对 11 位两级表。
/// 背景：标准亮度 AC 表 162 个码字里 86% 长于 9 位，9 位快表每次未命中都走逐位慢路径。
/// 两级表（2048 主表 + 192 子表，约 4.4 KB）覆盖全部码字、无慢路径，且体积在 L1 内。
/// 纯 16 位表（128 KB）已验证会因超出 L1 反而变慢（BL-65），故不再测。
///
/// 同进程交替 24 轮取末 6 轮中位（ADR-004 第 7 条）；跨进程绝对值在 23–40 ms 间漂移，不可比。
/// </summary>
internal static class JpegTableAbProbe
{
    public static int Run(string streamRoot)
    {
        const int width = 1920;
        const int height = 1080;
        var stride = width * 4;

        foreach (var profile in new[] { "WhiteNoise", "PhotoLike", "UiLowEntropy", "Gradient", "TextLike" })
        {
            var path = Path.Combine(streamRoot, $"JPEG-baseline-{profile}-{width}x{height}.bin");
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
            Console.WriteLine($"{profile,-14} 末 6 轮中位 {tail[tail.Length / 2]:F2} ms（24 轮最小 {samples.Min():F2}）");
        }

        return 0;
    }
}
