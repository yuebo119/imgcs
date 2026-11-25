// JPEG 色彩转换装载端两态对比（2026-11-25）。
//
// 生产 Load8 原形态：读 4 字节 + shuffle 零扩展，做两次再合并（约 5 条指令）。
// 新形态：一次读 8 字节 + `vpmovzxbd`（Avx2.ConvertToVector256Int32），2 条指令。
// 每批要装 Y/Cb/Cr 三次，所以每 8 像素省约 9 条指令。
//
// 判据：两态像素逐字节一致（同一算术，只换装载），且段级 ≥1.3×。
// 用法：--kernel jpeg-color-load [像素数]
using System.Diagnostics;
using ImgCs.Codecs.Jpeg.Kernels;

namespace ImgCs.Benchmarks;

internal static class JpegColorLoadProbe
{
    public static int Run(string? arg)
    {
        var pixels = arg is not null && int.TryParse(arg, out var n) ? n : 1920 * 1080;
        var y = new byte[pixels];
        var cb = new byte[pixels];
        var cr = new byte[pixels];
        var random = new Random(0xBEEF);
        for (var i = 0; i < pixels; i++)
        {
            y[i] = (byte)random.Next(0, 256);
            cb[i] = (byte)random.Next(0, 256);
            cr[i] = (byte)random.Next(0, 256);
        }

        var slow = new byte[pixels * 4];
        var fast = new byte[pixels * 4];

        ColorConvert.FastLoadEnabled = false;
        ColorConvert.YCbCrToRgbaPacked(y, cb, cr, slow, pixels);
        ColorConvert.FastLoadEnabled = true;
        ColorConvert.YCbCrToRgbaPacked(y, cb, cr, fast, pixels);

        var mismatch = 0;
        for (var i = 0; i < slow.Length; i++) if (slow[i] != fast[i]) mismatch++;
        Console.WriteLine($"像素差异 {mismatch}（要求 0）");

        var slowSamples = new List<double>();
        var fastSamples = new List<double>();
        for (var round = 0; round < 24; round++)
        {
            foreach (var useFast in new[] { false, true })
            {
                ColorConvert.FastLoadEnabled = useFast;
                var watch = Stopwatch.StartNew();
                ColorConvert.YCbCrToRgbaPacked(y, cb, cr, useFast ? fast : slow, pixels);
                watch.Stop();
                if (round < 18) continue;
                (useFast ? fastSamples : slowSamples).Add(watch.Elapsed.TotalMilliseconds);
            }
        }

        ColorConvert.FastLoadEnabled = true;
        var a = slowSamples.Min();
        var b = fastSamples.Min();
        Console.WriteLine($"旧装载 {a:F3} ms | vpmovzxbd {b:F3} ms | 加速 {a / b:F2}x");
        return mismatch == 0 && a / b >= 1.3 ? 0 : 1;
    }
}
