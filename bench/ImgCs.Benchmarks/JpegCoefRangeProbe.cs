// JPEG 量化后系数量级探针（2026-11-26）：回答「系数能否放进 int16」。
//
// 对五语料逐块做采样 + FDCT + 量化，统计量化后 64 个系数的最小/最大值。
// 判据：全部落在 ±32767 内 → short 存储可行；超了只能 int32。
//
// 用法：--kernel jpeg-coef-range
using ImgCs.Codecs.Jpeg;
using ImgCs.Codecs.Jpeg.Kernels;
using ImgCs.TestKit;

namespace ImgCs.Benchmarks;

internal static class JpegCoefRangeProbe
{
    // T.81 Annex K.1 标准亮度量化表（自然序）
    private static readonly byte[] LuminanceQuantNatural =
    [
        16, 11, 10, 16, 24, 40, 51, 61,
        12, 12, 14, 19, 26, 58, 60, 55,
        14, 13, 16, 24, 40, 57, 69, 56,
        14, 17, 22, 29, 51, 87, 80, 62,
        18, 22, 37, 56, 68, 109, 103, 77,
        24, 35, 55, 64, 81, 104, 113, 92,
        49, 64, 78, 87, 103, 121, 120, 101,
        72, 92, 95, 98, 112, 100, 103, 99,
    ];

    private static readonly byte[] LuminanceQuantZigZag = BuildZigZag();

    private static byte[] BuildZigZag()
    {
        var result = new byte[64];
        for (var i = 0; i < 64; i++) result[i] = LuminanceQuantNatural[ZigZag.ToNatural[i]];
        return result;
    }

    public static int Run(string? arg)
    {
        _ = arg;
        var profiles = new[]
        {
            TestCorpusProfile.WhiteNoise,
            TestCorpusProfile.Gradient,
            TestCorpusProfile.UiLowEntropy,
            TestCorpusProfile.PhotoLike,
            TestCorpusProfile.TextLike,
        };

        const int width = 1920;
        const int height = 1080;
        var stride = width * 4;
        var block = new int[64];
        var scratch = new int[64];

        foreach (var profile in profiles)
        {
            var rgba = TestCorpus.Build(profile, width, height, 7);
            Measure(profile.ToString(), "q85 标准表", rgba, stride, LuminanceQuantZigZag, block, scratch);
            Measure(profile.ToString(), "q100 全 1 表", rgba, stride, OnesQuantZigZag, block, scratch);
        }

        return 0;
    }

    private static readonly byte[] OnesQuantZigZag = Enumerable.Repeat((byte)1, 64).ToArray();

    private static void Measure(string profile, string label, byte[] rgba, int stride, byte[] quant, int[] block, int[] scratch)
    {
        const int width = 1920;
        const int height = 1080;
        int min = int.MaxValue, max = int.MinValue;
        long overShort = 0, total = 0;
        int dcMin = int.MaxValue, dcMax = int.MinValue;
        int rowMin = int.MaxValue, rowMax = int.MinValue; // 第一趟后 scratch 的量级

        for (var y = 0; y + 8 <= height; y += 8)
        {
            for (var x = 0; x + 8 <= width; x += 8)
            {
                LumaSample.SampleBlockAuto(rgba[(y * stride + x * 4)..], stride, block);
                ForwardDct.Transform(block, scratch, quant);
                for (var i = 0; i < 64; i++)
                {
                    var v = block[i];
                    if (v < min) min = v;
                    if (v > max) max = v;
                    if (v is < -32768 or > 32767) overShort++;
                    total++;
                }

                var dc = block[0];
                if (dc < dcMin) dcMin = dc;
                if (dc > dcMax) dcMax = dc;

                for (var i = 0; i < 64; i++)
                {
                    var s = scratch[i];
                    if (s < rowMin) rowMin = s;
                    if (s > rowMax) rowMax = s;
                }
            }
        }

        Console.WriteLine($"{profile,-14} {label,-12} 系数 [{min,8}, {max,8}] | DC [{dcMin,8}, {dcMax,8}] | 第一趟后 scratch [{rowMin,8}, {rowMax,8}] | 超 int16 {overShort}/{total}");
    }
}
