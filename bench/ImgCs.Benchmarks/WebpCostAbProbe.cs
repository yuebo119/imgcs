// WebP 无损编码模式选择与位写入优化对照（2026-11-28）。
//
// 目的：模式选择与第二遍残差已优化（cost SIMD + L 遍残差缓存），位写入段经三段归因
// 占判定语料 49.5%（--kernel webp-stat）。
// 形态 A（基线）：BitWriter 逐字节填位（AccumulatorEnabled = false）。
// 形态 B（候选）：BitWriter 64 位累加器批量落盘（每 32 位一次 4 字节写）。
// 同进程交替 24 轮取末 6 轮中位；两侧编码产物逐字节一致是前置条件。
//
// 用法：--kernel webp-cost-ab
using System.Diagnostics;
using ImgCs.Codecs.Webp;
using ImgCs.TestKit;

namespace ImgCs.Benchmarks;

internal static class WebpCostAbProbe
{
    public static int Run()
    {
        const int width = 1920;
        const int height = 1080;
        const int rounds = 24;
        const int tail = 6;

        foreach (var profile in new[] { TestCorpusProfile.UiLowEntropy, TestCorpusProfile.PhotoLike, TestCorpusProfile.TextLike, TestCorpusProfile.Gradient, TestCorpusProfile.WhiteNoise })
        {
            var rgba = TestCorpus.Build(profile, width, height, 0xBEEF);
            var bound = ImgCs.ImageCodec.GetMaxEncodedSize(width, height, ImgCs.ImageFormat.Webp, null);
            var destination = new byte[bound];
            var reference = new byte[bound];
            int referenceWritten = 0;

            Vp8lEncoder.CostSimd = true;
            if (!ImgCs.ImageCodec.TryEncode(rgba, width, height, width * 4, ImgCs.ImageFormat.Webp, null, destination, out referenceWritten, out var encodeError))
            {
                Console.WriteLine($"{profile}: 编码失败 {encodeError}");
                return 1;
            }
            Array.Copy(destination, reference, referenceWritten);

            var scalar = new List<double>();
            var simd = new List<double>();
            var mismatch = false;

            for (var i = 0; i < rounds; i++)
            {
                // 形态 A：位写入逐字节 + 遍历分离
                Vp8lEncoder.CostSimd = true;
                Vp8lEncoder.CacheResidual = true;
                Vp8lEncoder.BitWriter.AccumulatorEnabled = false;
                Vp8lEncoder.FusedScan = false;
                var watch = Stopwatch.StartNew();
                if (!ImgCs.ImageCodec.TryEncode(rgba, width, height, width * 4, ImgCs.ImageFormat.Webp, null, destination, out var writtenA, out _)) { Console.WriteLine("编码失败"); return 1; }
                watch.Stop();
                if (i >= rounds - tail) scalar.Add(watch.Elapsed.TotalMilliseconds);
                if (writtenA != referenceWritten || !destination.AsSpan(0, writtenA).SequenceEqual(reference.AsSpan(0, referenceWritten))) mismatch = true;

                // 形态 B：位写入 64 位累加器 + 遍历合并
                Vp8lEncoder.BitWriter.AccumulatorEnabled = true;
                Vp8lEncoder.FusedScan = true;
                watch.Restart();
                if (!ImgCs.ImageCodec.TryEncode(rgba, width, height, width * 4, ImgCs.ImageFormat.Webp, null, destination, out var writtenB, out _)) { Console.WriteLine("编码失败"); return 1; }
                watch.Stop();
                if (i >= rounds - tail) simd.Add(watch.Elapsed.TotalMilliseconds);
                if (writtenB != referenceWritten || !destination.AsSpan(0, writtenB).SequenceEqual(reference.AsSpan(0, referenceWritten))) mismatch = true;
            }

            // 段级：两形态各跑一次，读三段累计（同进程单发）
            Vp8lEncoder.BitWriter.AccumulatorEnabled = false;
            Vp8lEncoder.FusedScan = false;
            Vp8lEncoder.ProfilePhase = true;
            Vp8lEncoder.LastPhaseSplit = default;
            ImgCs.ImageCodec.TryEncode(rgba, width, height, width * 4, ImgCs.ImageFormat.Webp, null, destination, out _, out _);
            var phaseA = Vp8lEncoder.LastPhaseSplit;

            Vp8lEncoder.BitWriter.AccumulatorEnabled = true;
            Vp8lEncoder.FusedScan = true;
            Vp8lEncoder.LastPhaseSplit = default;
            ImgCs.ImageCodec.TryEncode(rgba, width, height, width * 4, ImgCs.ImageFormat.Webp, null, destination, out _, out _);
            var phaseB = Vp8lEncoder.LastPhaseSplit;

            Vp8lEncoder.ProfilePhase = false;
            Vp8lEncoder.BitWriter.AccumulatorEnabled = true;
            Vp8lEncoder.FusedScan = true;
            scalar.Sort();
            simd.Sort();
            var mid = (List<double> l) => (l[l.Count / 2 - 1] + l[l.Count / 2]) / 2;
            var a = mid(scalar);
            var b = mid(simd);
            Console.WriteLine($"{profile,-14} bytes {referenceWritten,9} | 基线 {a,7:F2} ms | 候选 {b,7:F2} ms | 端到端比值 {b / a,5:F3} | 位写入段 {phaseA.BitMs,6:F2} → {phaseB.BitMs,6:F2} ms（{phaseB.BitMs / phaseA.BitMs,5:F3}）| 产物{(mismatch ? "不一致!!" : "逐字节一致")}");
        }

        return 0;
    }
}
