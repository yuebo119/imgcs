// 整数 DCT 定点位宽探针（2026-11-26）：验证「4/5/6 位小整数矩阵」能否同时满足 int16 中间值与 JPEG 画质门槛。
//
// 背景：BL-69 的复活条件。若正向 DCT 矩阵元素是小整数（1/2 级），一趟 8 项累加的中间值可压进 int16，
// 整条链路能留在 16 位通路。代价是矩阵只能近似真 DCT（round(A * 2^bits)），画质会降。
//
// 判据：①一趟中间值 < 32767（int16 可行）；②往返 PSNR 与真 DCT 之差 ≤ 0.5 dB（JPEG 质量对等门槛）。
// 用法：--kernel jpeg-int-dct [位宽下限 位宽上限]
using System.Text;

namespace ImgCs.Benchmarks;

internal static class JpegIntDctProbe
{
    // T.81 Annex K.1 标准亮度量化表（自然序）
    private static readonly int[] BaseQuant =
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

    public static int Run(string? arg)
    {
        _ = arg;
        var a = BuildTrueDct();
        var quant = BuildQuantTable(85);

        Console.WriteLine("== 定点位宽上限（一趟 8 项累加，输入 ±128）==");
        foreach (var bits in new[] { 4, 5, 6, 7 })
        {
            var k = ScaleToInt(a, bits);
            var maxK = 0;
            foreach (var v in k) maxK = Math.Max(maxK, Math.Abs(v));
            var mid = 8 * 128 * maxK;
            Console.WriteLine($"{bits} 位: K max {maxK,3} | 一趟中间值 {mid,7} | fit int16 {(mid < 32767 ? "是" : "否")}");
        }

        Console.WriteLine();
        Console.WriteLine("== 量化往返 PSNR（标准亮度表 q85，200 个随机块）==");
        var basePsnr = RoundTripPsnr(a, scaleBits: 0, quant);
        Console.WriteLine($"真 DCT（浮点）: {basePsnr:F2} dB");

        foreach (var bits in new[] { 4, 5, 6 })
        {
            var k = ScaleToInt(a, bits);
            var psnr = RoundTripPsnrFixed(k, bits, quant);
            var delta = basePsnr - psnr;
            Console.WriteLine($"{bits} 位定点: {psnr:F2} dB | 与真 DCT 差 {delta:F2} dB | {(delta <= 0.5 ? "通过" : "超门槛")}");
        }

        return 0;
    }

    private static double[,] BuildTrueDct()
    {
        var m = new double[8, 8];
        for (var u = 0; u < 8; u++)
        {
            var cu = u == 0 ? 1.0 / Math.Sqrt(2) : 1.0;
            for (var x = 0; x < 8; x++) m[u, x] = 0.5 * cu * Math.Cos((2 * x + 1) * u * Math.PI / 16);
        }

        return m;
    }

    private static int[,] ScaleToInt(double[,] a, int bits)
    {
        var s = 1 << bits;
        var k = new int[8, 8];
        for (var u = 0; u < 8; u++)
        for (var x = 0; x < 8; x++) k[u, x] = (int)Math.Round(a[u, x] * s, MidpointRounding.AwayFromZero);
        return k;
    }

    private static int[] BuildQuantTable(int quality)
    {
        var scale = quality < 50 ? 5000 / quality : 200 - quality * 2;
        var q = new int[64];
        for (var i = 0; i < 64; i++) q[i] = Math.Clamp((BaseQuant[i] * scale + 50) / 100, 1, 255);
        return q;
    }

    private static double RoundTripPsnr(double[,] a, int scaleBits, int[] quant)
    {
        _ = scaleBits;
        var rng = new Random(7);
        var sumSq = 0.0;
        var count = 0;
        for (var b = 0; b < 200; b++)
        {
            var block = new double[8, 8];
            for (var y = 0; y < 8; y++)
            for (var x = 0; x < 8; x++) block[y, x] = rng.Next(0, 256) - 128;

            var f = Transform(a, block);
            for (var v = 0; v < 8; v++)
            for (var u = 0; u < 8; u++) f[v, u] = Math.Round(f[v, u] / quant[v * 8 + u]) * quant[v * 8 + u];

            var back = InverseTransform(a, f);
            for (var y = 0; y < 8; y++)
            for (var x = 0; x < 8; x++)
            {
                var v = back[y, x] + 128;
                v = Math.Clamp(v, 0, 255);
                var orig = block[y, x] + 128;
                sumSq += (v - orig) * (v - orig);
                count++;
            }
        }

        var mse = sumSq / count;
        return mse <= 0 ? double.PositiveInfinity : 10 * Math.Log10(255.0 * 255.0 / mse);
    }

    private static double RoundTripPsnrFixed(int[,] k, int bits, int[] quant)
    {
        var s = 1 << bits;
        var rng = new Random(7);
        var sumSq = 0.0;
        var count = 0;
        for (var b = 0; b < 200; b++)
        {
            var block = new int[8, 8];
            for (var y = 0; y < 8; y++)
            for (var x = 0; x < 8; x++) block[y, x] = rng.Next(0, 256) - 128;

            // 2D 正变换：F = K @ X @ K^T，缩放 2^(2*bits)
            var tmp = new long[8, 8];
            for (var u = 0; u < 8; u++)
            for (var y = 0; y < 8; y++)
            {
                long sum = 0;
                for (var x = 0; x < 8; x++) sum += (long)k[u, x] * block[y, x];
                tmp[u, y] = sum;
            }

            var f = new long[8, 8];
            for (var u = 0; u < 8; u++)
            for (var v = 0; v < 8; v++)
            {
                long sum = 0;
                for (var y = 0; y < 8; y++) sum += (long)k[v, y] * tmp[u, y];
                // 两趟共 2^(2*bits)，真 DCT 无缩放，故除以 2^(2*bits)
                var coeff = RoundDiv(sum, (long)1 << (2 * bits));
                f[v, u] = RoundDiv(coeff, quant[v * 8 + u]) * quant[v * 8 + u];
            }

            // 2D 反变换：X = K^T @ F @ K / 2^(2*bits)
            var tmp2 = new long[8, 8];
            for (var y = 0; y < 8; y++)
            for (var u = 0; u < 8; u++)
            {
                long sum = 0;
                for (var v = 0; v < 8; v++) sum += (long)k[v, y] * f[v, u];
                tmp2[y, u] = sum;
            }

            for (var y = 0; y < 8; y++)
            for (var x = 0; x < 8; x++)
            {
                long sum = 0;
                for (var u = 0; u < 8; u++) sum += (long)k[u, x] * tmp2[y, u];
                var v = RoundDiv(sum, (long)1 << (2 * bits)) + 128;
                v = Math.Clamp(v, 0, 255);
                var orig = block[y, x] + 128;
                sumSq += (double)(v - orig) * (v - orig);
                count++;
            }
        }

        var mse = sumSq / count;
        return mse <= 0 ? double.PositiveInfinity : 10 * Math.Log10(255.0 * 255.0 / mse);
    }

    private static double[,] Transform(double[,] a, double[,] x)
    {
        var tmp = new double[8, 8];
        for (var u = 0; u < 8; u++)
        for (var y = 0; y < 8; y++)
        {
            var sum = 0.0;
            for (var i = 0; i < 8; i++) sum += a[u, i] * x[y, i];
            tmp[u, y] = sum;
        }

        var f = new double[8, 8];
        for (var u = 0; u < 8; u++)
        for (var v = 0; v < 8; v++)
        {
            var sum = 0.0;
            for (var y = 0; y < 8; y++) sum += a[v, y] * tmp[u, y];
            f[v, u] = sum;
        }

        return f;
    }

    private static double[,] InverseTransform(double[,] a, double[,] f)
    {
        var tmp = new double[8, 8];
        for (var y = 0; y < 8; y++)
        for (var u = 0; u < 8; u++)
        {
            var sum = 0.0;
            for (var v = 0; v < 8; v++) sum += a[v, y] * f[v, u];
            tmp[y, u] = sum;
        }

        var x = new double[8, 8];
        for (var y = 0; y < 8; y++)
        for (var xx = 0; xx < 8; xx++)
        {
            var sum = 0.0;
            for (var u = 0; u < 8; u++) sum += a[u, xx] * tmp[y, u];
            x[y, xx] = sum;
        }

        return x;
    }

    private static long RoundDiv(long value, long divisor) =>
        value >= 0 ? (value + divisor / 2) / divisor : -((-value + divisor / 2) / divisor);
}
