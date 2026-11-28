// WebP 无损 m12 前缀和路径 A/B 沙盒（2026-11-28 第七十三轮）。
//
// 目的：ledger 197 复活条件「8 像素两批 Widen 且能摊薄 shuffle 的形态」指向的 m12
// 前缀和候选（BL-82 登记受阻于检测手法）。本轮实现 byte 域前缀和 + short 域精确
// clamp 检测 + 按批回退，经本探针同进程交替 24 轮末 6 轮中位判定：
// 双侧产物逐字节一致是前置条件，段级 ≥1.3× 才准入生产。
//
// 用法：--kernel webp-m12-prefix-ab [流目录]
using System.Diagnostics;

namespace ImgCs.Benchmarks;

internal static class WebpM12PrefixAbProbe
{
    public static int Run(string? streamDir)
    {
        var dir = streamDir ?? Path.Combine("bench", "corpus", "streams", "WebP");
        const int width = 1920;
        const int height = 1080;
        var files = Directory.GetFiles(dir, "WebP-lossless-*-1920x1080.bin").OrderBy(x => x).ToArray();
        if (files.Length == 0)
        {
            Console.WriteLine($"未找到流：{dir}");
            return 1;
        }

        var bufA = new byte[width * height * 4];
        var bufB = new byte[width * height * 4];

        foreach (var file in files)
        {
            var stream = File.ReadAllBytes(file);
            var name = Path.GetFileName(file);

            // 双侧基准产物（开关 off 为基准，on 为候选）
            ImgCs.Codecs.Webp.Vp8lDecoder.M12PrefixEnabled = false;
            if (!ImgCs.ImageCodec.TryDecodeInto(stream, bufA, width * 4, out _, out var errA))
            {
                Console.WriteLine($"{name} 基准解码失败：{errA}");
                return 1;
            }

            ImgCs.Codecs.Webp.Vp8lDecoder.M12PrefixEnabled = true;
            if (!ImgCs.ImageCodec.TryDecodeInto(stream, bufB, width * 4, out _, out var errB))
            {
                Console.WriteLine($"{name} 候选解码失败：{errB}");
                return 1;
            }

            var identical = bufA.AsSpan().SequenceEqual(bufB);

            // 同进程交替 24 轮（每轮 off/on 各一次），取末 6 轮各自中位
            var offTimes = new List<double>();
            var onTimes = new List<double>();
            for (var round = 0; round < 24; round++)
            {
                double Measure(bool on)
                {
                    ImgCs.Codecs.Webp.Vp8lDecoder.M12PrefixEnabled = on;
                    var watch = Stopwatch.StartNew();
                    ImgCs.ImageCodec.TryDecodeInto(stream, bufA, width * 4, out _, out _);
                    watch.Stop();
                    return watch.Elapsed.TotalMilliseconds;
                }

                var off = Measure(false);
                var on = Measure(true);
                if (round >= 18)
                {
                    offTimes.Add(off);
                    onTimes.Add(on);
                }
            }

            offTimes.Sort();
            onTimes.Sort();
            var offMed = offTimes[offTimes.Count / 2];
            var onMed = onTimes[onTimes.Count / 2];

            // 段级：预测段计时（PhaseTrace，各自单跑一次）
            ImgCs.Codecs.Webp.Vp8lDecoder.LastPredictorMs = 0;
            ImgCs.Codecs.Webp.Vp8lDecoder.PhaseTrace = true;
            ImgCs.Codecs.Webp.Vp8lDecoder.M12PrefixEnabled = false;
            ImgCs.ImageCodec.TryDecodeInto(stream, bufA, width * 4, out _, out _);
            var predOff = ImgCs.Codecs.Webp.Vp8lDecoder.LastPredictorMs;
            ImgCs.Codecs.Webp.Vp8lDecoder.LastPredictorMs = 0;
            ImgCs.Codecs.Webp.Vp8lDecoder.M12PrefixEnabled = true;
            ImgCs.ImageCodec.TryDecodeInto(stream, bufB, width * 4, out _, out _);
            var predOn = ImgCs.Codecs.Webp.Vp8lDecoder.LastPredictorMs;
            ImgCs.Codecs.Webp.Vp8lDecoder.PhaseTrace = false;
            ImgCs.Codecs.Webp.Vp8lDecoder.M12PrefixEnabled = false;

            Console.WriteLine(
                $"{name,-40} 一致={identical} | 整链 off {offMed,7:F2} on {onMed,7:F2}（{offMed / onMed:F3}x）"
                + $" | 预测段 off {predOff,6:F2} on {predOn,6:F2}（{predOff / Math.Max(predOn, 0.001):F3}x）");
        }

        return 0;
    }
}
