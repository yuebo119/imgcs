// WebP 无损 cross-color 取证探针：subtract-green 前置对预测残差熵的影响（体积上界估计）。
using ImgCs.Codecs.Webp;
using ImgCs.TestKit;

namespace ImgCs.Benchmarks;

internal static class WebpColorProbe
{
    public static void Run()
    {
        const int width = 1920;
        const int height = 1080;
        Console.WriteLine("| 语料 | 现状残差熵 B | SG 前置残差熵 B | 收益 |");
        Console.WriteLine("|---|---:|---:|---:|");
        foreach (var profile in new[] { TestCorpusProfile.UiLowEntropy, TestCorpusProfile.PhotoLike, TestCorpusProfile.TextLike, TestCorpusProfile.Gradient })
        {
            var rgba = TestCorpus.Build(profile, width, height, 0xBEEF);
            var pixels = new uint[width * height];
            for (var i = 0; i < pixels.Length; i++)
            {
                var o = i * 4;
                pixels[i] = (uint)(rgba[o + 3] << 24 | rgba[o] << 16 | rgba[o + 1] << 8 | rgba[o + 2]);
            }

            var plain = ResidualEntropy(pixels, width, height);
            var sg = ResidualEntropy(ApplySubtractGreen(pixels), width, height);
            Console.WriteLine($"| {profile} | {plain:F0} | {sg:F0} | {(plain - sg) / plain * 100:F1}% |");
        }
    }

    private static uint[] ApplySubtractGreen(uint[] pixels)
    {
        var result = new uint[pixels.Length];
        for (var i = 0; i < pixels.Length; i++)
        {
            var argb = pixels[i];
            var green = (int)((argb >> 8) & 0xFF);
            var red = (int)(((argb >> 16) & 0xFF) - green) & 0xFF;
            var blue = (int)((argb & 0xFF) - green) & 0xFF;
            result[i] = (argb & 0xFF00FF00) | (uint)(red << 16) | (uint)blue;
        }

        return result;
    }

    private static double ResidualEntropy(uint[] pixels, int width, int height)
    {
        // 与生产同一预测路径产出残差，再按通道算字节熵总和（不含码表开销，作上界比较）
        var residual = Vp8lEncoder.BuildPredictorResidualForProbe(pixels, width, height);
        var a = new byte[residual.Length];
        var r = new byte[residual.Length];
        var g = new byte[residual.Length];
        var b = new byte[residual.Length];
        for (var i = 0; i < residual.Length; i++)
        {
            a[i] = (byte)(residual[i] >> 24);
            r[i] = (byte)(residual[i] >> 16);
            g[i] = (byte)(residual[i] >> 8);
            b[i] = (byte)residual[i];
        }

        return (ChannelEntropy(a) + ChannelEntropy(r) + ChannelEntropy(g) + ChannelEntropy(b)) / 8.0;
    }

    private static double ChannelEntropy(byte[] data)
    {
        Span<int> hist = stackalloc int[256];
        foreach (var v in data) hist[v]++;
        double entropy = 0;
        foreach (var count in hist)
        {
            if (count == 0) continue;
            var p = (double)count / data.Length;
            entropy -= p * Math.Log2(p);
        }

        return entropy * data.Length;
    }
}
