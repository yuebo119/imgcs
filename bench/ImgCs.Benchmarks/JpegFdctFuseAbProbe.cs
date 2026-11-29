// JPEG FDCT 两趟全展开 + scratch 中转消除的 A/B（2026-11-30 /goal 轮）。
//
// 背景：JitDisasm（Tier1，DOTNET_TieredCompilation=0）显示 TransformInt32Shared 的两个
// 8 次循环均未被 JIT 展开：每行带索引 lea 与边界分支（cmp/jge），且一趟输出落盘
// scratch（64×int32 写）后二趟再装载 s0-s7。vpmulld 已用 {1to8} 广播内存操作数
// （矩阵不占寄存器），故寄存器预算足够把 8 行一趟输出驻留为寄存器、彻底消 scratch。
//
// A：现实现 TransformInt32Shared（scratch 往返）。
// B：源级全展开两趟，一趟 8 行结果驻留 Vector256 局部，二趟直接用，无 scratch。
// 同进程交替 24 轮取末 6 轮中位；两侧输出逐值一致是前置条件。
//
// 用法：--kernel jpeg-fdct-fuse-ab [<块数>]，缺省 4096
using System.Diagnostics;
using System.Runtime.Intrinsics;
using ImgCs.Codecs.Jpeg.Kernels;

namespace ImgCs.Benchmarks;

internal static class JpegFdctFuseAbProbe
{
    public static int Run(string? arg)
    {
        var blocks = arg is not null && int.TryParse(arg, out var n) ? n : 4096;
        var pixels = new int[blocks * 64];
        var random = new Random(0xBEEF);
        for (var i = 0; i < pixels.Length; i++) pixels[i] = random.Next(-128, 128);

        var quant = new byte[64];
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
        for (var i = 0; i < 64; i++) quant[i] = (byte)Math.Max(1, (baseTable[i] * 30 + 50) / 100);

        var scratch = new int[128];
        var blockA = new int[64];
        var blockB = new int[64];
        var outputA = new int[blocks * 64];
        var outputB = new int[blocks * 64];

        void RunA(int[] dst)
        {
            for (var b = 0; b < blocks; b++)
            {
                pixels.AsSpan(b * 64, 64).CopyTo(blockA);
                ForwardDct.Transform(blockA, scratch, quant);
                blockA.CopyTo(dst, b * 64);
            }
        }

        void RunB(int[] dst)
        {
            for (var b = 0; b < blocks; b++)
            {
                pixels.AsSpan(b * 64, 64).CopyTo(blockB);
                TransformFused(blockB, quant);
                blockB.CopyTo(dst, b * 64);
            }
        }

        // 前置：两侧逐值一致
        RunA(outputA);
        RunB(outputB);
        var mismatch = 0;
        var firstBad = -1;
        for (var i = 0; i < outputA.Length; i++)
        {
            if (outputA[i] != outputB[i])
            {
                mismatch++;
                if (firstBad < 0) firstBad = i;
            }
        }
        Console.WriteLine($"产物对拍：{mismatch} / {outputA.Length} 处不一致（须为 0），首个不一致索引 {firstBad}");
        if (firstBad >= 0)
        {
            var b = firstBad / 64;
            Console.WriteLine($"  块 {b} 位置 {firstBad % 64}：A={outputA[firstBad]} B={outputB[firstBad]}");
            Console.WriteLine($"  输入块：{string.Join(",", pixels.AsSpan(b * 64, 8).ToArray())}...");
        }
        if (mismatch != 0) return 1;

        for (var i = 0; i < 3; i++)
        {
            RunA(outputA);
            RunB(outputB);
        }

        const int Rounds = 24;
        var aTimes = new double[Rounds];
        var bTimes = new double[Rounds];
        for (var r = 0; r < Rounds; r++)
        {
            if ((r & 1) == 0)
            {
                aTimes[r] = Time(() => RunA(outputA));
                bTimes[r] = Time(() => RunB(outputB));
            }
            else
            {
                bTimes[r] = Time(() => RunB(outputB));
                aTimes[r] = Time(() => RunA(outputA));
            }
        }

        var aMed = Median(Tail(aTimes));
        var bMed = Median(Tail(bTimes));
        Console.WriteLine($"A（现实现 scratch 往返）：{aMed:F3} ms（{blocks} 块）");
        Console.WriteLine($"B（全展开消 scratch）：{bMed:F3} ms");
        Console.WriteLine($"B/A = {bMed / aMed:F4}");
        return 0;
    }

    /// <summary>
    /// 候选：两趟源级全展开。一趟 8 行结果驻留 Vector256 局部（无 scratch 落盘），
    /// 二趟按列累加 8 个驻留行（矩阵走 {1to8} 广播内存操作数，不占寄存器），
    /// 舍入与量化与 TransformInt32Shared 逐运算一致。
    /// </summary>
    private static void TransformFused(int[] block, byte[] quantZigZag)
    {
        var rounding1 = Vector256.Create(1 << 13);
        var rounding2 = Vector256.Create(1 << 19);
        ref var blockRef = ref System.Runtime.InteropServices.MemoryMarshal.GetArrayDataReference(block);

        // 一趟：8 行完全展开，行结果驻留 r0..r7
        var r0 = Row(block, 0, rounding1);
        var r1 = Row(block, 1, rounding1);
        var r2 = Row(block, 2, rounding1);
        var r3 = Row(block, 3, rounding1);
        var r4 = Row(block, 4, rounding1);
        var r5 = Row(block, 5, rounding1);
        var r6 = Row(block, 6, rounding1);
        var r7 = Row(block, 7, rounding1);

        // 二趟：按 v 全展开，acc = Σ_y ry * Matrix[y*8+v]
        for (var v = 0; v < 8; v++)
        {
            var acc = Vector256.Multiply(r0, Vector256.Create(ForwardDct.Matrix[v]));
            acc = Vector256.Add(acc, Vector256.Multiply(r1, Vector256.Create(ForwardDct.Matrix[8 + v])));
            acc = Vector256.Add(acc, Vector256.Multiply(r2, Vector256.Create(ForwardDct.Matrix[16 + v])));
            acc = Vector256.Add(acc, Vector256.Multiply(r3, Vector256.Create(ForwardDct.Matrix[24 + v])));
            acc = Vector256.Add(acc, Vector256.Multiply(r4, Vector256.Create(ForwardDct.Matrix[32 + v])));
            acc = Vector256.Add(acc, Vector256.Multiply(r5, Vector256.Create(ForwardDct.Matrix[40 + v])));
            acc = Vector256.Add(acc, Vector256.Multiply(r6, Vector256.Create(ForwardDct.Matrix[48 + v])));
            acc = Vector256.Add(acc, Vector256.Multiply(r7, Vector256.Create(ForwardDct.Matrix[56 + v])));

            var rounded = Vector256.ShiftRightArithmetic(Vector256.Add(acc, rounding2), 20);
            QuantizeRow(rounded, ref System.Runtime.CompilerServices.Unsafe.Add(ref blockRef, v * 8), quantZigZag, v);
        }
    }

    private static Vector256<int> Row(int[] block, int y, Vector256<int> rounding)
    {
        var rowBase = y * 8;
        var matrix = ForwardDct.Matrix;
        var acc = Vector256.Multiply(Vector256.Create(block[rowBase]), Vector256.Create<int>(matrix.AsSpan(0, 8)));
        acc = Vector256.Add(acc, Vector256.Multiply(Vector256.Create(block[rowBase + 1]), Vector256.Create<int>(matrix.AsSpan(8, 8))));
        acc = Vector256.Add(acc, Vector256.Multiply(Vector256.Create(block[rowBase + 2]), Vector256.Create<int>(matrix.AsSpan(16, 8))));
        acc = Vector256.Add(acc, Vector256.Multiply(Vector256.Create(block[rowBase + 3]), Vector256.Create<int>(matrix.AsSpan(24, 8))));
        acc = Vector256.Add(acc, Vector256.Multiply(Vector256.Create(block[rowBase + 4]), Vector256.Create<int>(matrix.AsSpan(32, 8))));
        acc = Vector256.Add(acc, Vector256.Multiply(Vector256.Create(block[rowBase + 5]), Vector256.Create<int>(matrix.AsSpan(40, 8))));
        acc = Vector256.Add(acc, Vector256.Multiply(Vector256.Create(block[rowBase + 6]), Vector256.Create<int>(matrix.AsSpan(48, 8))));
        acc = Vector256.Add(acc, Vector256.Multiply(Vector256.Create(block[rowBase + 7]), Vector256.Create<int>(matrix.AsSpan(56, 8))));
        return Vector256.ShiftRightArithmetic(Vector256.Add(acc, rounding), 14);
    }

    private static void QuantizeRow(Vector256<int> coefficients, ref int destination, byte[] quantZigZag, int row)
    {
        // 与 TransformInt32Shared 的非 SkipQuantize 路径逐运算一致（natural 序 divisor/half）
        var divisor = Vector256.Create(QuantDivisor(quantZigZag).AsSpan(row * 8, 8));
        var half = Vector256.Create(QuantHalf(quantZigZag).AsSpan(row * 8, 8));
        var magnitude = Vector256.Abs(coefficients);
        var shifted = Vector256.Add(magnitude, half);
        var quotient = Vector256.ConvertToInt32(
            Vector256.Divide(Vector256.ConvertToSingle(shifted), divisor));
        var sign = Vector256.ShiftRightArithmetic(coefficients, 31);
        var quantized = Vector256.Subtract(Vector256.Xor(quotient, sign), sign);
        Vector256.StoreUnsafe(quantized, ref destination);
    }

    // 量化表 natural 序缓存（与 ForwardDct.EnsureQuantVectors 同口径）
    [ThreadStatic] private static byte[]? _cacheSource;
    [ThreadStatic] private static float[]? _divisor;
    [ThreadStatic] private static int[]? _half;

    private static float[] QuantDivisor(byte[] quantZigZag)
    {
        Ensure(quantZigZag);
        return _divisor!;
    }

    private static int[] QuantHalf(byte[] quantZigZag)
    {
        Ensure(quantZigZag);
        return _half!;
    }

    private static void Ensure(byte[] quantZigZag)
    {
        if (ReferenceEquals(quantZigZag, _cacheSource)) return;
        var divisor = _divisor ??= new float[64];
        var half = _half ??= new int[64];
        for (var i = 0; i < 64; i++)
        {
            var q = quantZigZag[NaturalIndex(i)];
            divisor[i] = q;
            half[i] = q >> 1;
        }

        _cacheSource = quantZigZag;
    }

    private static int NaturalIndex(int i) => ForwardDct.NaturalToZigZag[i];

    private static double Time(Action action)
    {
        var sw = Stopwatch.StartNew();
        action();
        sw.Stop();
        return sw.Elapsed.TotalMilliseconds;
    }

    private static double[] Tail(double[] all)
    {
        var sorted = new double[6];
        Array.Copy(all, all.Length - 6, sorted, 0, 6);
        Array.Sort(sorted);
        return sorted;
    }

    private static double Median(double[] sorted) => (sorted[2] + sorted[3]) / 2;
}
