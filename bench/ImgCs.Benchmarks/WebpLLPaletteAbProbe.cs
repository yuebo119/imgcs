// WebP 无损调色板打包「索引预生成」同进程 A/B（T-F09，2026-12-04 优化方案第二批）。
//
// 背景：调色板路径（≤256 色）主循环每像素一次 Dictionary<uint,int> 查找，外加 px / bundle
// 与 px % bundle 两次整数除法（bundle 是运行时值，JIT 不能常量折叠）。
// A 版在 PreparePixels 建表时同步写 byte[] 索引，打包只读数组并按 bundle 分四条循环。
//
// A：IndexPrebuildEnabled=true。B：false（旧路径）。产物逐字节一致是前置条件。
// 同进程 ABBA 24 轮取末 6 轮中位。
//
// 用法：--kernel webp-ll-palette-ab [颜色数，缺省 200；16 色以下触发 bundle≥2]
using System.Diagnostics;

namespace ImgCs.Benchmarks;

internal static class WebpLLPaletteAbProbe
{
    public static int Run(string? arg)
    {
        var colors = arg is not null && int.TryParse(arg, out var c) ? Math.Clamp(c, 2, 256) : 200;
        const int width = 1920;
        const int height = 1080;

        // 色块图：每 8×8 块一色，保证颜色数确定且能被 LZ77 强压缩（贴近 UI/图标形态）
        var rgba = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var index = (x >> 3) + (y >> 3) * (width >> 3);
                index %= colors;
                var i = (y * width + x) * 4;
                rgba[i] = (byte)(index * 37 + 20);
                rgba[i + 1] = (byte)(index * 71 + 40);
                rgba[i + 2] = (byte)(index * 113 + 60);
                rgba[i + 3] = 255;
            }
        }

        var bound = ImgCs.ImageCodec.GetMaxEncodedSize(width, height, ImgCs.ImageFormat.Webp);
        var outA = new byte[bound];
        var outB = new byte[bound];

        int Encode(byte[] destination)
        {
            return ImgCs.ImageCodec.TryEncodeWebp(rgba, width, height, width * 4, destination, out var written, out var error)
                ? written
                : -1;
        }

        ImgCs.Codecs.Webp.Vp8lEncoder.IndexPrebuildEnabled = true;
        var writtenA = Encode(outA);
        ImgCs.Codecs.Webp.Vp8lEncoder.IndexPrebuildEnabled = false;
        var writtenB = Encode(outB);
        ImgCs.Codecs.Webp.Vp8lEncoder.IndexPrebuildEnabled = true;

        if (writtenA < 0 || writtenB < 0)
        {
            Console.WriteLine("编码失败");
            return 1;
        }

        var mismatch = writtenA != writtenB;
        for (var i = 0; i < Math.Min(writtenA, writtenB); i++)
        {
            if (outA[i] != outB[i]) mismatch = true;
        }

        Console.WriteLine($"颜色数 {colors}（bundle={(colors <= 2 ? 8 : colors <= 4 ? 4 : colors <= 16 ? 2 : 1)}）产物对拍：{(mismatch ? "不一致" : "逐字节一致")}（{writtenA} B）");
        if (mismatch) return 1;

        for (var i = 0; i < 3; i++)
        {
            ImgCs.Codecs.Webp.Vp8lEncoder.IndexPrebuildEnabled = true;
            Encode(outA);
            ImgCs.Codecs.Webp.Vp8lEncoder.IndexPrebuildEnabled = false;
            Encode(outB);
        }

        const int Rounds = 24;
        var aTimes = new double[Rounds];
        var bTimes = new double[Rounds];
        for (var r = 0; r < Rounds; r++)
        {
            if ((r & 1) == 0)
            {
                ImgCs.Codecs.Webp.Vp8lEncoder.IndexPrebuildEnabled = true;
                aTimes[r] = Time();
                ImgCs.Codecs.Webp.Vp8lEncoder.IndexPrebuildEnabled = false;
                bTimes[r] = Time();
            }
            else
            {
                ImgCs.Codecs.Webp.Vp8lEncoder.IndexPrebuildEnabled = false;
                bTimes[r] = Time();
                ImgCs.Codecs.Webp.Vp8lEncoder.IndexPrebuildEnabled = true;
                aTimes[r] = Time();
            }
        }

        ImgCs.Codecs.Webp.Vp8lEncoder.IndexPrebuildEnabled = true;

        var aMed = Median(Tail(aTimes));
        var bMed = Median(Tail(bTimes));
        Console.WriteLine($"A（索引预生成）：{aMed:F3} ms");
        Console.WriteLine($"B（字典 + 除取模）：{bMed:F3} ms");
        Console.WriteLine($"A/B = {aMed / bMed:F4}（<1 表示 A 更快）");

        double Time()
        {
            var sw = Stopwatch.StartNew();
            Encode(outA);
            sw.Stop();
            return sw.Elapsed.TotalMilliseconds;
        }

        return 0;
    }

    private static double Median(double[] values)
    {
        var sorted = (double[])values.Clone();
        Array.Sort(sorted);
        return sorted[sorted.Length / 2];
    }

    private static double[] Tail(double[] all)
    {
        var sorted = new double[6];
        Array.Copy(all, all.Length - 6, sorted, 0, 6);
        return sorted;
    }
}
