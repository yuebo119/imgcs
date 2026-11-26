// JPEG 色彩转换定点宽度与批宽对照（2026-11-26）。
//
// Q16 版（生产旧）：Vector256<int> 8 lane，系数 ×2^16，乘积 1.18e7，必须 int32。
// Q7-8 版（当前生产）：Vector128<short> 8 lane，系数 ×2^7，乘积 2.9e4 fit int16。
// Q7-16 版（候选）：Vector256<short> 16 lane，同样 Q7 系数，每条指令处理两倍数据。
//
// 判据：Q7-16 与 Q7-8 逐像素一致；三态耗时。
// 用法：--kernel jpeg-color-q7 [像素数]
using System.Diagnostics;
using ImgCs.Codecs.Jpeg.Kernels;

namespace ImgCs.Benchmarks;

internal static class JpegColorQ7Probe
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

        var q16 = new byte[pixels * 4];
        var q7 = new byte[pixels * 4];
        var q7v = new byte[pixels * 4];

        ColorConvert.YCbCrToRgbaPacked(y, cb, cr, q16, pixels);
        ColorConvert.YCbCrToRgbaQ7(y, cb, cr, q7, pixels);
        ColorConvert.YCbCrToRgbaQ7Vector256(y, cb, cr, q7v, pixels);

        Report("Q7-8 对 Q16", q16, q7, pixels);
        Report("Q7-16 对 Q7-8", q7, q7v, pixels);

        var t16 = Measure(() => ColorConvert.YCbCrToRgbaPacked(y, cb, cr, q16, pixels));
        var t8 = Measure(() => ColorConvert.YCbCrToRgbaQ7(y, cb, cr, q7, pixels));
        var t256 = Measure(() => ColorConvert.YCbCrToRgbaQ7Vector256(y, cb, cr, q7v, pixels));

        Console.WriteLine($"Q16 Vector256<int>   {t16:F3} ms");
        Console.WriteLine($"Q7-8 Vector128<short> {t8:F3} ms | Q7-16/Q7-8 {t256 / t8:F3}（<1 表示 16 lane 更快）");
        Console.WriteLine($"Q7-16 Vector256<short> {t256:F3} ms");
        return 0;
    }

    private static void Report(string label, byte[] a, byte[] b, int pixels)
    {
        long mismatch = 0;
        long maxDelta = 0;
        double sumSq = 0;
        long count = 0;
        for (var i = 0; i < pixels; i++)
        {
            for (var c = 0; c < 3; c++)
            {
                var x = a[i * 4 + c];
                var z = b[i * 4 + c];
                if (x != z) mismatch++;
                var d = Math.Abs(x - z);
                if (d > maxDelta) maxDelta = d;
                sumSq += (double)d * d;
                count++;
            }
        }

        var mse = count > 0 ? sumSq / count : 0;
        var psnr = mse <= 0 ? double.PositiveInfinity : 10 * Math.Log10(255.0 * 255.0 / mse);
        Console.WriteLine($"{label,-16} 差异 {mismatch}/{count}（{mismatch * 100.0 / count:F2}%）| 最大差 {maxDelta} | PSNR {psnr:F2} dB");
    }

    private static double Measure(Action action)
    {
        var samples = new List<double>();
        for (var round = 0; round < 24; round++)
        {
            var watch = Stopwatch.StartNew();
            action();
            watch.Stop();
            if (round < 18) continue;
            samples.Add(watch.Elapsed.TotalMilliseconds);
        }

        return samples.Min();
    }
}
