// VP8 B_PRED 子模式分布探针（2026-11-28）。
//
// 目的：重建段的预测子段（UiLowEntropy 判定语料 5.00 ms，占重建 36.6%）从未单独优化。
// WebP 无损逆预测的先例（第 65 轮 BL-80）：mode 分布高度集中时开 top 模式专用路径
// （m2 专用 34×）。本探针经 PhaseTrace 门控的 BModeHistogram 测真实流的 16 子模式分布，
// 判定「top 模式专用路径」候选是否成立。
//
// 用法：--kernel vp8-bmode-hist
using ImgCs.Codecs.Webp.Vp8;
using ImgCs.TestKit;

namespace ImgCs.Benchmarks;

internal static class Vp8BModeHistProbe
{
    public static int Run()
    {
        const int width = 1920;
        const int height = 1080;
        var names = new[] { "B_DC", "B_TM", "B_VE", "B_HE", "B_LD", "B_RD", "B_VR", "B_VL", "B_HD", "B_HU" };
        foreach (var profile in new[] { TestCorpusProfile.UiLowEntropy, TestCorpusProfile.PhotoLike, TestCorpusProfile.TextLike, TestCorpusProfile.Gradient, TestCorpusProfile.WhiteNoise })
        {
            var rgba = TestCorpus.Build(profile, width, height, 0xBEEF);
            using var image = SixLabors.ImageSharp.Image.LoadPixelData<SixLabors.ImageSharp.PixelFormats.Rgba32>(rgba, width, height);
            using var stream = new MemoryStream();
            image.Save(stream, new SixLabors.ImageSharp.Formats.Webp.WebpEncoder { Quality = 75 });
            var webp = stream.ToArray();

            var destination = new byte[width * height * 4];
            Array.Clear(Vp8Decoder.BModeHistogram);
            Vp8Decoder.PhaseTrace = true;
            if (!ImgCs.ImageCodec.TryDecodeInto(webp, destination, width * 4, out _, out var decodeError, DecodeOptions.Default))
            {
                Console.WriteLine($"{profile}: 解码失败 {decodeError}");
                Vp8Decoder.PhaseTrace = false;
                return 1;
            }
            Vp8Decoder.PhaseTrace = false;

            var hist = Vp8Decoder.BModeHistogram;
            var total = hist.Sum();
            var parts = new List<string>();
            for (var m = 0; m < 10; m++)
            {
                if (hist[m] == 0) continue;
                parts.Add($"{names[m]} {hist[m] * 100.0 / total:F1}%");
            }

            // B_PRED 宏块占比：16 的倍数关系反推（每 B_PRED 宏块恰 16 个子模式）
            Console.WriteLine($"{profile,-14} 子模式总数 {total,9}（B_PRED 宏块 {total / 16,6}）| {string.Join(" / ", parts)}");
        }

        return 0;
    }
}
