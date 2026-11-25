// YCbCr→RGBA 16 位 packed 沙盒（2026-11-25）——**负结论，未接入生产**。
//
// 现有生产形态 `YCbCrToRgbaPacked`：8 像素/批，Vector256<int>（8 lane），
// 每批 4 次 pmulld + 6 次 ClampVector128 + 2 次 PackRgba（shuffle 交织）。
// 本条试 16 位形态：16 像素/批，Vector256<short>，定点乘法用 pmulhrsw（一次完成乘 + 舍入右移 15）。
//
// 实测：Q16 8px 3.605 ms 对 Q15 16px 15.688 ms = **0.23×**（慢 4.3 倍），像素差异 26.3%、最大 2 LSB。
// 原因：
//   ①16 位路径的打包是标量（16 次 clamp + 64 次字节写），把该段成本放大 4 倍，
//      说明瓶颈在**打包与内存写**，不在计算宽度——8 lane 的 pmulld 不是短板；
//   ②1.402 / 1.772 这类系数超 signed short，必须用 Q14 再左移 1 位补偿，多一条指令且损失 1 位精度。
// 本条不做。复活条件 = 出现能一次性把 3 个通道交织成 RGBA 的 16 位打包形态（无标量回退）。
//
// 用法：--kernel color16 [像素数]（保留为证据入口）
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using ImgCs.Codecs.Jpeg.Kernels;

namespace ImgCs.Benchmarks;

internal static class ColorConvert16Probe
{
    // Q14 常数（pmulhrsw 固定 >>15，1.402 一类系数超 signed short，故用 Q14 再左移 1 位补偿）
    private const short KR = 22970;   // 1.402 × 2^14
    private const short KG1 = 5638;   // 0.344136 × 2^14
    private const short KG2 = 11700;  // 0.714136 × 2^14
    private const short KB = 29032;   // 1.772 × 2^14

    public static int Run(string? arg)
    {
        var pixels = arg is not null && int.TryParse(arg, out var n) ? n : 1920 * 1080;
        if (!Avx2.IsSupported)
        {
            Console.WriteLine("本机不支持 AVX2");
            return 0;
        }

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

        var baseline = new byte[pixels * 4];
        var candidate = new byte[pixels * 4];
        ColorConvert.YCbCrToRgbaPacked(y, cb, cr, baseline, pixels);
        Convert16(y, cb, cr, candidate, pixels);

        long different = 0;
        var maxDelta = 0;
        for (var i = 0; i < baseline.Length; i++)
        {
            var delta = Math.Abs(baseline[i] - candidate[i]);
            if (delta == 0) continue;
            different++;
            if (delta > maxDelta) maxDelta = delta;
        }

        Console.WriteLine($"像素差异 {different * 100.0 / baseline.Length:F3}%，最大 {maxDelta} LSB");

        var baselineSamples = new List<double>();
        var candidateSamples = new List<double>();
        for (var round = 0; round < 24; round++)
        {
            foreach (var use16 in new[] { false, true })
            {
                var watch = Stopwatch.StartNew();
                if (use16) Convert16(y, cb, cr, candidate, pixels);
                else ColorConvert.YCbCrToRgbaPacked(y, cb, cr, baseline, pixels);
                watch.Stop();
                if (round < 18) continue;
                (use16 ? candidateSamples : baselineSamples).Add(watch.Elapsed.TotalMilliseconds);
            }
        }

        var a = baselineSamples.Min();
        var b = candidateSamples.Min();
        Console.WriteLine($"Q16 8px {a:F3} ms | Q15 16px {b:F3} ms | 加速 {a / b:F2}x");
        return maxDelta <= 1 && a / b >= 1.3 ? 0 : 1;
    }

    private static void Convert16(ReadOnlySpan<byte> y, ReadOnlySpan<byte> cb, ReadOnlySpan<byte> cr, Span<byte> destination, int pixels)
    {
        var bias = Vector256.Create((short)128);
        var zero = Vector256<short>.Zero;
        var max = Vector256.Create((short)255);
        Span<short> r = stackalloc short[16];
        Span<short> g = stackalloc short[16];
        Span<short> b = stackalloc short[16];

        var i = 0;
        for (; i + 16 <= pixels; i += 16)
        {
            var yv = Avx2.ConvertToVector256Int16(Vector128.Create<byte>(y.Slice(i, 16)));
            var cbv = Vector256.Subtract(Avx2.ConvertToVector256Int16(Vector128.Create<byte>(cb.Slice(i, 16))), bias);
            var crv = Vector256.Subtract(Avx2.ConvertToVector256Int16(Vector128.Create<byte>(cr.Slice(i, 16))), bias);

            var rv = Vector256.Add(yv, Vector256.ShiftLeft(Avx2.MultiplyHighRoundScale(crv, Vector256.Create(KR)), 1));
            var gv = Vector256.Subtract(yv, Vector256.ShiftLeft(Vector256.Add(
                Avx2.MultiplyHighRoundScale(cbv, Vector256.Create(KG1)),
                Avx2.MultiplyHighRoundScale(crv, Vector256.Create(KG2))), 1));
            var bv = Vector256.Add(yv, Vector256.ShiftLeft(Avx2.MultiplyHighRoundScale(cbv, Vector256.Create(KB)), 1));

            rv.CopyTo(r);
            gv.CopyTo(g);
            bv.CopyTo(b);

            for (var lane = 0; lane < 16; lane++)
            {
                var offset = (i + lane) * 4;
                destination[offset] = (byte)Math.Clamp(r[lane], (short)0, (short)255);
                destination[offset + 1] = (byte)Math.Clamp(g[lane], (short)0, (short)255);
                destination[offset + 2] = (byte)Math.Clamp(b[lane], (short)0, (short)255);
                destination[offset + 3] = 255;
            }

            _ = zero;
            _ = max;
        }

        for (; i < pixels; i++)
        {
            var luma = y[i];
            var blue = cb[i] - 128;
            var red = cr[i] - 128;
            var rv = luma + ((red * 91881 + 32768) >> 16);
            var gv = luma - ((blue * 22554 + red * 46802 + 32768) >> 16);
            var bv = luma + ((blue * 116130 + 32768) >> 16);
            var offset = i * 4;
            destination[offset] = (byte)Math.Clamp(rv, 0, 255);
            destination[offset + 1] = (byte)Math.Clamp(gv, 0, 255);
            destination[offset + 2] = (byte)Math.Clamp(bv, 0, 255);
            destination[offset + 3] = 255;
        }
    }
}
