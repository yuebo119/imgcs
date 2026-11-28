// WebP 无损编码模式选择优化对照（2026-11-28）。
//
// 目的：模式选择段及其第二遍残差计算占 WebP-lossless enc 的大头。
// 形态 A（基线）：CostSimd 开（已采纳的 PABSB+PSADBW cost 累加）+ CacheResidual 关
//               （L 获胜也重算第二遍残差）。
// 形态 B（候选）：再加 CacheResidual 开（L 获胜时用第一遍已算的 delta 作残差，
//               跳过第二遍整块重算；L 获胜率 82.0% UiLow / 89.5% PhotoLike）。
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
                // 形态 A：cost SIMD 开、残差缓存关
                Vp8lEncoder.CostSimd = true;
                Vp8lEncoder.CacheResidual = false;
                var watch = Stopwatch.StartNew();
                if (!ImgCs.ImageCodec.TryEncode(rgba, width, height, width * 4, ImgCs.ImageFormat.Webp, null, destination, out var writtenA, out _)) { Console.WriteLine("编码失败"); return 1; }
                watch.Stop();
                if (i >= rounds - tail) scalar.Add(watch.Elapsed.TotalMilliseconds);
                if (writtenA != referenceWritten || !destination.AsSpan(0, writtenA).SequenceEqual(reference.AsSpan(0, referenceWritten))) mismatch = true;

                // 形态 B：cost SIMD 开、残差缓存开
                Vp8lEncoder.CostSimd = true;
                Vp8lEncoder.CacheResidual = true;
                watch.Restart();
                if (!ImgCs.ImageCodec.TryEncode(rgba, width, height, width * 4, ImgCs.ImageFormat.Webp, null, destination, out var writtenB, out _)) { Console.WriteLine("编码失败"); return 1; }
                watch.Stop();
                if (i >= rounds - tail) simd.Add(watch.Elapsed.TotalMilliseconds);
                if (writtenB != referenceWritten || !destination.AsSpan(0, writtenB).SequenceEqual(reference.AsSpan(0, referenceWritten))) mismatch = true;
            }

            // 段级：两形态各跑一次，读模式选择段与第二遍残差累计（同进程单发）
            Vp8lEncoder.CostSimd = true;
            Vp8lEncoder.CacheResidual = false;
            Vp8lEncoder.ProfileResidual = true;
            Vp8lEncoder.LastResidualMs = 0;
            ImgCs.ImageCodec.TryEncode(rgba, width, height, width * 4, ImgCs.ImageFormat.Webp, null, destination, out _, out _);
            var segA = Vp8lEncoder.LastSelectMs;
            var resA = Vp8lEncoder.LastResidualMs;

            Vp8lEncoder.CacheResidual = true;
            Vp8lEncoder.LastResidualMs = 0;
            ImgCs.ImageCodec.TryEncode(rgba, width, height, width * 4, ImgCs.ImageFormat.Webp, null, destination, out _, out _);
            var segB = Vp8lEncoder.LastSelectMs;
            var resB = Vp8lEncoder.LastResidualMs;

            Vp8lEncoder.ProfileResidual = false;
            Vp8lEncoder.CacheResidual = true;
            scalar.Sort();
            simd.Sort();
            var mid = (List<double> l) => (l[l.Count / 2 - 1] + l[l.Count / 2]) / 2;
            var a = mid(scalar);
            var b = mid(simd);
            Console.WriteLine($"{profile,-14} bytes {referenceWritten,9} | 基线 {a,7:F2} ms | 候选 {b,7:F2} ms | 端到端比值 {b / a,5:F3} | 模式选择段 {segA,6:F2} → {segB,6:F2}（{segB / segA,5:F3}）残差 {resA,6:F2} → {resB,6:F2} | 产物{(mismatch ? "不一致!!" : "逐字节一致")}");
        }

        return 0;
    }
}
