// WebP 无损编码模式选择 cost SIMD 对照（2026-11-28）。
//
// 目的：模式选择段占 WebP-lossless enc 43-58%（--kernel webp-stat，UiLow 42.8 ms），
// 其内循环每像素的 cost 累加是 4 次 WrappedDelta（and + cmp + 条件减 + add）。
// 候选：改 PABSB + PSADBW（Ssse3.Abs + SumAbsoluteDifferences）一次出 4 通道绝对值和。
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
                Vp8lEncoder.CostSimd = false;
                var watch = Stopwatch.StartNew();
                if (!ImgCs.ImageCodec.TryEncode(rgba, width, height, width * 4, ImgCs.ImageFormat.Webp, null, destination, out var writtenA, out _)) { Console.WriteLine("编码失败"); return 1; }
                watch.Stop();
                if (i >= rounds - tail) scalar.Add(watch.Elapsed.TotalMilliseconds);
                if (writtenA != referenceWritten || !destination.AsSpan(0, writtenA).SequenceEqual(reference.AsSpan(0, referenceWritten))) mismatch = true;

                Vp8lEncoder.CostSimd = true;
                watch.Restart();
                if (!ImgCs.ImageCodec.TryEncode(rgba, width, height, width * 4, ImgCs.ImageFormat.Webp, null, destination, out var writtenB, out _)) { Console.WriteLine("编码失败"); return 1; }
                watch.Stop();
                if (i >= rounds - tail) simd.Add(watch.Elapsed.TotalMilliseconds);
                if (writtenB != referenceWritten || !destination.AsSpan(0, writtenB).SequenceEqual(reference.AsSpan(0, referenceWritten))) mismatch = true;
            }

            // 段级：两形态各跑一次，读模式选择段累计（同进程单发，各读一次）
            Vp8lEncoder.CostSimd = false;
            ImgCs.ImageCodec.TryEncode(rgba, width, height, width * 4, ImgCs.ImageFormat.Webp, null, destination, out _, out _);
            var segA = Vp8lEncoder.LastSelectMs;

            Vp8lEncoder.CostSimd = true;
            ImgCs.ImageCodec.TryEncode(rgba, width, height, width * 4, ImgCs.ImageFormat.Webp, null, destination, out _, out _);
            var segB = Vp8lEncoder.LastSelectMs;

            Vp8lEncoder.CostSimd = true;
            scalar.Sort();
            simd.Sort();
            var mid = (List<double> l) => (l[l.Count / 2 - 1] + l[l.Count / 2]) / 2;
            var a = mid(scalar);
            var b = mid(simd);
            Console.WriteLine($"{profile,-14} bytes {referenceWritten,9} | 标量 {a,7:F2} ms | SIMD {b,7:F2} ms | 端到端比值 {b / a,5:F3} | 模式选择段 {segA,6:F2} → {segB,6:F2} ms（{segB / segA,5:F3}） | 产物{(mismatch ? "不一致!!" : "逐字节一致")}");
        }

        return 0;
    }
}
