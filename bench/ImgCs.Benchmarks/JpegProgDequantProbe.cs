// 渐进式 JPEG 末遍重建的 Dequantize 形态对照（2026-11-27）。
//
// 背景：渐进式段归因（--kernel jpeg-prog-phases）显示末遍重建段恒定为 4.7–5.05 ms（五语料一致），
// 其中 Dequantize 是标量逐元素循环（ZigZag 序查表 + natural 序散写），该形态在证伪索引中无记录。
// 本探针同进程对照生产标量形态与「自然序量化表预排 + Vector256 批量乘」形态。
//
// 用法：--kernel jpeg-prog-dequant [<块数>]，缺省 4096
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using ImgCs.Codecs.Jpeg;

namespace ImgCs.Benchmarks;

internal static class JpegProgDequantProbe
{
    public static int Run(string? arg)
    {
        var blocks = arg is not null && int.TryParse(arg, out var n) ? n : 4096;
        var random = new Random(0xBEEF);
        var coefficients = new int[blocks * 64];
        // 渐进式系数范围：首扫 Al=2 时 AC 为 (值<<2)，取 ±8192 覆盖典型幅度
        for (var i = 0; i < coefficients.Length; i++) coefficients[i] = random.Next(-8192, 8192);

        // 真实 q85 亮度量化表（zigzag 序），与 JpegFdctAbProbe 同源
        var quantValues = new int[64];
        byte[] baseTable =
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
        for (var i = 0; i < 64; i++) quantValues[i] = Math.Max(1, (baseTable[i] * 30 + 50) / 100);

        // 自然序量化表：quantNat[natural] = quantValues[zigzag]
        var quantNat = new int[64];
        for (var z = 0; z < 64; z++) quantNat[ZigZag.ToNatural[z]] = quantValues[z];

        var outScalar = new int[blocks * 64];
        var outVector = new int[blocks * 64];

        void ScalarAll()
        {
            for (var b = 0; b < blocks; b++)
                DequantizeScalar(coefficients.AsSpan(b * 64, 64), quantValues, outScalar.AsSpan(b * 64, 64));
        }

        void VectorAll()
        {
            for (var b = 0; b < blocks; b++)
                DequantizeVector(coefficients.AsSpan(b * 64, 64), quantNat, outVector.AsSpan(b * 64, 64));
        }

        try
        {
            // 逐值一致校验（整数乘法精确，向量化不应改变任何值）
            ScalarAll();
            VectorAll();
            for (var i = 0; i < outScalar.Length; i++)
            {
                if (outScalar[i] != outVector[i])
                {
                    Console.WriteLine($"逐值校验失败：index {i} 标量 {outScalar[i]} 向量 {outVector[i]}");
                    return 1;
                }
            }

            for (var i = 0; i < 3; i++)
            {
                ScalarAll();
                VectorAll();
            }

            const int Rounds = 24;
            var scalarTimes = new double[Rounds];
            var vectorTimes = new double[Rounds];
            for (var r = 0; r < Rounds; r++)
            {
                // 顺序轮换消除先后效应
                if ((r & 1) == 0)
                {
                    scalarTimes[r] = Time(ScalarAll);
                    vectorTimes[r] = Time(VectorAll);
                }
                else
                {
                    vectorTimes[r] = Time(VectorAll);
                    scalarTimes[r] = Time(ScalarAll);
                }
            }

            var ms = Median(scalarTimes, Rounds - 6);
            var mv = Median(vectorTimes, Rounds - 6);
            Console.WriteLine(
                $"jpeg.prog.dequant {blocks} 块 | 标量 {ms:F3} ms | 向量 {mv:F3} ms | "
                + $"向量/标量 {mv / ms:F3}x（快 {ms / mv:F2}x）| 逐值一致");
        }
        finally
        {
            // 无全局开关需要复位
        }

        return 0;
    }

    // 生产形态（JpegProgressiveDecoder.Dequantize 逐字复刻）
    private static void DequantizeScalar(ReadOnlySpan<int> coefficients, ReadOnlySpan<int> quant, Span<int> destination)
    {
        for (var zigzag = 0; zigzag < 64; zigzag++)
        {
            var natural = ZigZag.ToNatural[zigzag];
            destination[natural] = coefficients[natural] * quant[zigzag];
        }
    }

    // 候选形态：自然序量化表预排，8 系数一批 Vector256 乘
    private static void DequantizeVector(ReadOnlySpan<int> coefficients, ReadOnlySpan<int> quantNat, Span<int> destination)
    {
        ref var c0 = ref MemoryMarshal.GetReference(coefficients);
        ref var q0 = ref MemoryMarshal.GetReference(quantNat);
        ref var d0 = ref MemoryMarshal.GetReference(destination);
        for (var i = 0; i < 64; i += 8)
        {
            var c = Vector256.LoadUnsafe(ref c0, (nuint)i);
            var q = Vector256.LoadUnsafe(ref q0, (nuint)i);
            (c * q).StoreUnsafe(ref d0, (nuint)i);
        }
    }

    private static double Time(Action action)
    {
        var sw = Stopwatch.StartNew();
        action();
        sw.Stop();
        return sw.Elapsed.TotalMilliseconds;
    }

    private static double Median(double[] xs, int from)
    {
        var tail = xs[from..];
        Array.Sort(tail);
        return tail.Length % 2 == 1 ? tail[tail.Length / 2] : (tail[tail.Length / 2 - 1] + tail[tail.Length / 2]) / 2;
    }
}
