// progressive 精修段寄存器驻留 A/B（2026-11-30 J-N6）。
//
// A：现实现 DecodeAcRefine（每符号/修正位跨 ref-struct 调用边界）。
// B：DecodeAcRefineInline（buffer/bitCount 局部驻留，快表/慢路径/修正位全局部化，
//    JpegProgressiveDecoder.AcRefineInlineEnabled 门控）。
// 同进程交替 24 轮取末 6 轮中位；两侧全图产物逐字节一致是前置条件
// （位消费序列任何分叉都会被对拍捕获）。
//
// 用法：--kernel progressive-refine-ab [<JPEG-progressive 流目录>]，缺省 bench/corpus/streams/JPEG
using System.Diagnostics;
using ImgCs.Codecs.Jpeg;

namespace ImgCs.Benchmarks;

internal static class ProgressiveRefineAbProbe
{
    public static int Run(string? root)
    {
        var dir = root ?? Path.Combine("bench", "corpus", "streams", "JPEG");
        const int width = 1920;
        const int height = 1080;
        var destination = new byte[width * height * 4];
        var outputA = new byte[width * height * 4];
        var outputB = new byte[width * height * 4];
        var mismatchTotal = 0;

        foreach (var profile in new[] { "WhiteNoise", "PhotoLike", "UiLowEntropy", "Gradient", "TextLike", "MixedPanels" })
        {
            var path = Path.Combine(dir, $"JPEG-progressive-{profile}-{width}x{height}.bin");
            if (!File.Exists(path)) continue;
            var stream = File.ReadAllBytes(path);

            JpegProgressiveDecoder.AcRefineInlineEnabled = false;
            JpegProgressiveDecoder.AcFirstInlineEnabled = false;
            var okA = ImgCs.ImageCodec.TryDecodeInto(stream, outputA, width * 4, out _, out var errA, DecodeOptions.Default);
            JpegProgressiveDecoder.AcRefineInlineEnabled = true;
            JpegProgressiveDecoder.AcFirstInlineEnabled = true;
            var okB = ImgCs.ImageCodec.TryDecodeInto(stream, outputB, width * 4, out _, out var errB, DecodeOptions.Default);
            Console.WriteLine($"{profile,-14} A ok={okA} err={errA} | B ok={okB} err={errB}");

            var mismatch = 0;
            var first = -1;
            for (var i = 0; i < outputA.Length; i++)
            {
                if (outputA[i] != outputB[i])
                {
                    mismatch++;
                    if (first < 0) first = i;
                }
            }
            mismatchTotal += mismatch;
            Console.WriteLine($"{profile,-14} 产物差异 {mismatch}（须为 0）" + (first >= 0 ? $" 首个 {first}（行 {first / 7680} 列 {(first % 7680) / 4} 通道 {first % 4}）：A={outputA[first]} B={outputB[first]}" : ""));
            if (mismatch != 0) return 1;

            const int Rounds = 24;
            var aTimes = new double[Rounds];
            var bTimes = new double[Rounds];
            var cTimes = new double[Rounds];
            for (var i = 0; i < 3; i++)
            {
                JpegProgressiveDecoder.AcRefineInlineEnabled = false;
                JpegProgressiveDecoder.AcFirstInlineEnabled = false;
                ImgCs.ImageCodec.TryDecodeInto(stream, destination, width * 4, out _, out _, DecodeOptions.Default);
                JpegProgressiveDecoder.AcFirstInlineEnabled = true;
                ImgCs.ImageCodec.TryDecodeInto(stream, destination, width * 4, out _, out _, DecodeOptions.Default);
                JpegProgressiveDecoder.AcRefineInlineEnabled = true;
                ImgCs.ImageCodec.TryDecodeInto(stream, destination, width * 4, out _, out _, DecodeOptions.Default);
            }

            for (var r = 0; r < Rounds; r++)
            {
                JpegProgressiveDecoder.AcRefineInlineEnabled = false;
                JpegProgressiveDecoder.AcFirstInlineEnabled = false;
                aTimes[r] = Time(stream, destination);
                JpegProgressiveDecoder.AcRefineInlineEnabled = false;
                JpegProgressiveDecoder.AcFirstInlineEnabled = true;
                bTimes[r] = Time(stream, destination);
                JpegProgressiveDecoder.AcRefineInlineEnabled = true;
                JpegProgressiveDecoder.AcFirstInlineEnabled = true;
                cTimes[r] = Time(stream, destination);
            }

            var aMed = Median(Tail(aTimes));
            var bMed = Median(Tail(bTimes));
            var cMed = Median(Tail(cTimes));
            Console.WriteLine($"{profile,-14} A（跨调用）{aMed,7:F2} | B（首扫驻留）{bMed,7:F2} B/A={bMed / aMed:F4} | C（双驻留）{cMed,7:F2} C/A={cMed / aMed:F4}");
        }

        JpegProgressiveDecoder.AcRefineInlineEnabled = false;
        Console.WriteLine(mismatchTotal == 0 ? "全部语料产物逐字节一致" : $"!! 存在产物差异 {mismatchTotal}");
        return mismatchTotal == 0 ? 0 : 1;
    }

    private static double Time(byte[] stream, byte[] destination)
    {
        var sw = Stopwatch.StartNew();
        ImgCs.ImageCodec.TryDecodeInto(stream, destination, 1920 * 4, out _, out _, DecodeOptions.Default);
        sw.Stop();
        return sw.Elapsed.TotalMilliseconds;
    }

    private static double[] Tail(double[] all)
    {
        var sorted = new double[6];
        Array.Copy(all, all.Length - 6, sorted, 0, 6);
        Array.Sort(sorted);
        return sorted;
    }

    private static double Median(double[] sorted) => (sorted[2] + sorted[3]) / 2;
}
