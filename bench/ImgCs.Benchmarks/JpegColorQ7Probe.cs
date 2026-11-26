// JPEG 色彩转换定点宽度两态对比（2026-11-26）。
//
// Q16 版（生产）：Vector256<int> 8 lane，系数 ×2^16（CrToR=91881），乘积最大 1.18e7，必须 int32。
// Q7 版（沙盒）：Vector128<short> 8 lane，系数 ×2^7（CrToR=179），乘积最大 2.9e4，fit int16，
//                pmullw（5 周期）替代 pmulld（10 周期），寄存器与带宽减半。
//
// 判据：耗时比值 + 逐像素差异（含 PSNR），产物必变（精度降约 0.5 LSB）。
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

        ColorConvert.YCbCrToRgbaPacked(y, cb, cr, q16, pixels);
        ColorConvert.YCbCrToRgbaQ7(y, cb, cr, q7, pixels);

        long mismatch = 0;
        long maxDelta = 0;
        double sumSq = 0;
        long count = 0;
        for (var i = 0; i < pixels; i++)
        {
            var offset = i * 4;
            for (var c = 0; c < 3; c++)
            {
                var a = q16[offset + c];
                var b = q7[offset + c];
                if (a != b) mismatch++;
                var d = Math.Abs(a - b);
                if (d > maxDelta) maxDelta = d;
                sumSq += (double)d * d;
                count++;
            }
        }

        var mse = count > 0 ? sumSq / count : 0;
        var psnr = mse <= 0 ? double.PositiveInfinity : 10 * Math.Log10(255.0 * 255.0 / mse);
        Console.WriteLine($"像素差异 {mismatch}/{count}（{mismatch * 100.0 / count:F2}%）| 最大差 {maxDelta} | Q7 对 Q16 PSNR {psnr:F2} dB");

        var q16Samples = new List<double>();
        var q7Samples = new List<double>();
        for (var round = 0; round < 24; round++)
        {
            foreach (var useQ7 in new[] { false, true })
            {
                var watch = Stopwatch.StartNew();
                if (useQ7) ColorConvert.YCbCrToRgbaQ7(y, cb, cr, q7, pixels);
                else ColorConvert.YCbCrToRgbaPacked(y, cb, cr, q16, pixels);
                watch.Stop();
                if (round < 18) continue;
                (useQ7 ? q7Samples : q16Samples).Add(watch.Elapsed.TotalMilliseconds);
            }
        }

        var a16 = q16Samples.Min();
        var a7 = q7Samples.Min();
        Console.WriteLine($"Q16 Vector256<int> {a16:F3} ms | Q7 Vector128<short> {a7:F3} ms | Q7/Q16 {a7 / a16:F3}（<1 表示 Q7 更快）");
        return 0;
    }
}
