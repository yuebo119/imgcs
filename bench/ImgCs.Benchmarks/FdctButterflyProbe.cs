// FDCT 蝶形沙盒（2026-11-25）——**负结论，未接入生产**。
//
// 背景：编码侧 FDCT 走矩阵法，两趟各 64 次 pmulld（Vector256 通道 = 输出系数 u），
// 乘加数与并行维度无关，固定 64 次/趟。台账 BL-32 试过 AAN 标量蝶形（慢 1.97×，需无理归一化）。
// 本条试 Loeffler 整数蝶形（与生产 IDCT 同一组 13 位常数）。
//
// 实测结论：
//   ①标量蝶形 2.081 ms 对矩阵法 1.349 ms = **0.65×**（慢 35%），与 BL-32 同向；
//   ②列并行化有结构性障碍：正向蝶形的偶数部分量级是 2×像素、奇数部分乘 2^13，
//      两半的移位不同（偶数 <<2 / 奇数 >>11），同一趟里无法用一条向量指令完成，
//      必须拆成两组向量分别移位再合并，并行收益被抵消；
//   ③数值上还需要精确的 Loeffler 正向缩放推导（本探针的一维校验显示偶数项符号与量级仍未对齐），
//      且蝶形舍入与矩阵法不同，产物字节必然改变。
// 综合：不做。复活条件 = 出现能统一奇偶缩放的蝶形形态，且负责人接受产物变化。
//
// 本探针保留为「别重开」的证据入口：--kernel fdct-butterfly 会打印上述各项实测值。
using System.Diagnostics;
using ImgCs.Codecs.Jpeg.Kernels;

namespace ImgCs.Benchmarks;

internal static class FdctButterflyProbe
{
    private const int ConstBits = 13;

    private const int F0298 = 2446;
    private const int F0390 = 3196;
    private const int F0541 = 4433;
    private const int F0765 = 6270;
    private const int F0899 = 7373;
    private const int F1175 = 9633;
    private const int F1501 = 12299;
    private const int F1847 = 15137;
    private const int F1961 = 16069;
    private const int F2053 = 16819;
    private const int F2562 = 20995;
    private const int F3072 = 25172;

    public static int Run(string? arg)
    {
        var blocks = arg is not null && int.TryParse(arg, out var n) ? n : 4096;
        var pixels = new int[blocks * 64];
        var random = new Random(0xBEEF);
        for (var i = 0; i < pixels.Length; i++) pixels[i] = random.Next(0, 256);

        var quant = new byte[64];
        for (var i = 0; i < 64; i++) quant[i] = (byte)Math.Max(1, (i % 8 + 1) * 4);

        // 1) 数值校验：先一维（定位公式），再二维
        Span<int> oneIn = stackalloc int[] { 10, -20, 30, -40, 50, -60, 70, -80 };
        Span<int> oneOut = stackalloc int[8];
        Forward(oneIn, oneOut, pass1: true);
        Console.WriteLine("一维输出：" + string.Join(",", oneOut.ToArray()));
        var oneRef = new double[8];
        for (var k = 0; k < 8; k++)
        {
            var ck = k == 0 ? 1.0 / Math.Sqrt(2) : 1.0;
            var sum1d = 0.0;
            for (var idx = 0; idx < 8; idx++) sum1d += oneIn[idx] * Math.Cos((2 * idx + 1) * k * Math.PI / 16);
            oneRef[k] = sum1d * ck / 2;
        }

        Console.WriteLine("一维参考：" + string.Join(",", oneRef.Select(v => v.ToString("F2"))));

        // 2) 二维
        var reference = new double[64];
        ReferenceDct(pixels.AsSpan(0, 64), reference);
        Span<int> probe = stackalloc int[64];
        TransformButterflyScalar(pixels.AsSpan(0, 64), probe);
        Console.WriteLine($"浮点校验：最大相对误差 {MaxRelativeError(probe, reference) * 100:F2}%");

        var matrixCoeffs = new int[blocks * 64];
        var butterflyCoeffs = new int[blocks * 64];
        var buffer = new int[64];
        var scratch = new int[64];

        for (var b = 0; b < blocks; b++)
        {
            Array.Copy(pixels, b * 64, buffer, 0, 64);
            ForwardDct.Transform(buffer, scratch, quant);
            Array.Copy(buffer, 0, matrixCoeffs, b * 64, 64);
            TransformButterflyScalar(pixels.AsSpan(b * 64, 64), scratch);
            for (var i = 0; i < 64; i++) butterflyCoeffs[b * 64 + i] = Quantize(scratch[i], quant[i]);
        }

        ReportDiff("蝶形 vs 矩阵法（量化后）", matrixCoeffs, butterflyCoeffs);

        // 3) 速度：同进程交替 A/B，24 轮取末 6 轮最小
        var matrixSamples = new List<double>();
        var butterflySamples = new List<double>();
        for (var round = 0; round < 24; round++)
        {
            foreach (var useButterfly in new[] { false, true })
            {
                var watch = Stopwatch.StartNew();
                for (var b = 0; b < blocks; b++)
                {
                    if (useButterfly) TransformButterflyScalar(pixels.AsSpan(b * 64, 64), scratch);
                    else
                    {
                        Array.Copy(pixels, b * 64, buffer, 0, 64);
                        ForwardDct.Transform(buffer, scratch, quant);
                    }
                }

                watch.Stop();
                if (round < 18) continue;
                (useButterfly ? butterflySamples : matrixSamples).Add(watch.Elapsed.TotalMilliseconds);
            }
        }

        var m = matrixSamples.Min();
        var s = butterflySamples.Min();
        Console.WriteLine($"矩阵法（含量化）{m:F3} ms | 标量蝶形（仅变换）{s:F3} ms | 加速 {m / s:F2}x");
        return 0;
    }

    /// <summary>最小二乘标定缩放后算残差：能区分「缩放错」与「形状错」。</summary>
    private static double MaxRelativeError(ReadOnlySpan<int> actual, double[] expected)
    {
        var num = 0.0;
        var den = 0.0;
        for (var i = 0; i < 64; i++)
        {
            num += actual[i] * expected[i];
            den += expected[i] * expected[i];
        }

        if (den <= 0) return double.NaN;
        var scale = num / den;
        var maxRel = 0.0;
        for (var i = 0; i < 64; i++)
        {
            if (Math.Abs(expected[i]) < 1e-3) continue;
            var rel = Math.Abs(actual[i] / scale - expected[i]) / Math.Abs(expected[i]);
            if (rel > maxRel) maxRel = rel;
        }

        return maxRel;
    }

    private static void ReportDiff(string label, int[] baseline, int[] candidate)
    {
        long different = 0;
        var maxDelta = 0;
        for (var i = 0; i < baseline.Length; i++)
        {
            var delta = Math.Abs(baseline[i] - candidate[i]);
            if (delta == 0) continue;
            different++;
            if (delta > maxDelta) maxDelta = delta;
        }

        Console.WriteLine($"{label}：不同 {different * 100.0 / baseline.Length:F2}%，最大差 {maxDelta}");
    }

    private static int Quantize(int coefficient, int quant)
    {
        if (quant == 0) return coefficient;
        return coefficient >= 0
            ? (coefficient + quant / 2) / quant
            : -((-coefficient + quant / 2) / quant);
    }

    private static void ReferenceDct(ReadOnlySpan<int> pixels, double[] output)
    {
        for (var u = 0; u < 8; u++)
        {
            var cu = u == 0 ? 1.0 / Math.Sqrt(2) : 1.0;
            for (var v = 0; v < 8; v++)
            {
                var cv = v == 0 ? 1.0 / Math.Sqrt(2) : 1.0;
                var sum = 0.0;
                for (var y = 0; y < 8; y++)
                {
                    for (var x = 0; x < 8; x++)
                    {
                        sum += (pixels[y * 8 + x] - 128)
                            * Math.Cos((2 * x + 1) * v * Math.PI / 16)
                            * Math.Cos((2 * y + 1) * u * Math.PI / 16);
                    }
                }

                output[u * 8 + v] = sum * cu * cv / 4;
            }
        }
    }

    public static void TransformButterflyScalar(ReadOnlySpan<int> pixels, Span<int> output)
    {
        Span<int> rows = stackalloc int[64];
        Span<int> column = stackalloc int[8];
        Span<int> result = stackalloc int[8];

        for (var y = 0; y < 8; y++)
        {
            for (var x = 0; x < 8; x++) column[x] = pixels[y * 8 + x] - 128;
            Forward(column, result, pass1: true);
            for (var u = 0; u < 8; u++) rows[y * 8 + u] = result[u];
        }

        for (var x = 0; x < 8; x++)
        {
            for (var y = 0; y < 8; y++) column[y] = rows[y * 8 + x];
            Forward(column, result, pass1: false);
            for (var u = 0; u < 8; u++) output[u * 8 + x] = result[u];
        }
    }

    /// <summary>8 点正向 DCT（Loeffler 蝶形）。pass1 时偶数部分 &lt;&lt;2、奇数部分 &gt;&gt;11（对齐 2^13 常数）；
    /// pass2 统一 &gt;&gt;18（ConstBits + Pass1Bits + 3）。</summary>
    private static void Forward(ReadOnlySpan<int> input, Span<int> output, bool pass1)
    {
        var d0 = input[0];
        var d1 = input[1];
        var d2 = input[2];
        var d3 = input[3];
        var d4 = input[4];
        var d5 = input[5];
        var d6 = input[6];
        var d7 = input[7];

        var t0 = d0 + d7;
        var t7 = d0 - d7;
        var t1 = d1 + d6;
        var t6 = d1 - d6;
        var t2 = d2 + d5;
        var t5 = d2 - d5;
        var t3 = d3 + d4;
        var t4 = d3 - d4;

        var t10 = t0 + t3;
        var t13 = t0 - t3;
        var t11 = t1 + t2;
        var t12 = t1 - t2;

        var z1 = (t12 + t13) * F0541;
        var e2 = z1 + t13 * -F1847;
        var e6 = z1 + t12 * F0765;

        var z2 = t4 + t7;
        var z3 = t5 + t6;
        var z4 = t4 + t6;
        var z5 = t5 + t7;
        var z6 = (z4 + z5) * F1175;

        var o4 = t4 * F0298;
        var o5 = t5 * F2053;
        var o6 = t6 * F3072;
        var o7 = t7 * F1501;
        z2 *= -F0899;
        z3 *= -F2562;
        z4 *= -F1961;
        z5 *= -F0390;
        z4 += z6;
        z5 += z6;
        o4 += z2 + z4;
        o5 += z3 + z5;
        o6 += z3 + z4;
        o7 += z2 + z5;

        if (pass1)
        {
            // 偶数部分是 2×像素、奇数部分乘 2^13，两者差 2^13：偶数 <<2、奇数 >>11 即对齐
            const int oddShift = ConstBits - 2;
            var oddRound = 1 << (oddShift - 1);
            output[0] = (t10 + t11) << 2;
            output[4] = (t10 - t11) << 2;
            output[2] = (e2 + oddRound) >> oddShift;
            output[6] = (e6 + oddRound) >> oddShift;
            output[1] = (o7 + oddRound) >> oddShift;
            output[3] = (o6 + oddRound) >> oddShift;
            output[5] = (o5 + oddRound) >> oddShift;
            output[7] = (o4 + oddRound) >> oddShift;
        }
        else
        {
            const int evenShift = ConstBits + 2;
            const int oddShift = ConstBits + 2 + 3;
            var evenRound = 1 << (evenShift - 1);
            var oddRound = 1 << (oddShift - 1);
            output[0] = (t10 + t11 + evenRound) >> evenShift;
            output[4] = (t10 - t11 + evenRound) >> evenShift;
            output[2] = (e2 + oddRound) >> oddShift;
            output[6] = (e6 + oddRound) >> oddShift;
            output[1] = (o7 + oddRound) >> oddShift;
            output[3] = (o6 + oddRound) >> oddShift;
            output[5] = (o5 + oddRound) >> oddShift;
            output[7] = (o4 + oddRound) >> oddShift;
        }
    }
}
