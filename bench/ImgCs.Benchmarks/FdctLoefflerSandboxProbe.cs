// FDCT 蝶形网络 vs 矩阵法性能沙盒（2026-11-29，用户授权重试 BL-69/176 证伪项）。
//
// 目的：JPEG enc 两键的 FDCT 段是 vpmulld 吞吐极限（矩阵法两趟各 64 次 vpmulld），
// Loeffler 蝶形网络（约 11 乘 + 29 加/点）在 8 列并行下 vpmulld 数量少 31%。
// BL-69/176 证伪的是标量蝶形（0.67×）与 AAN 8 列并行（0.66×，量化路径拖累），
// 「纯 Loeffler 蝶形网络 vs 矩阵网络」的指令级对比未做。
//
// 口径：本沙盒只测性能不验证数学——蝶形网络复用 IdctVector 的 Loeffler 蝶形与
// 8×8 转置骨架（指令形态与 FDCT 蝶形完全同构：同样的 13 个常数向量、同样的
// 蝴蝶/旋转结构、无分支、数据无关），因此「蝶形网络 vs 矩阵网络」的耗时差
// 即为「若 FDCT 蝶形可正确构造」的性能上界参考。正确 FDCT 蝶形（Bᵀ 网络）的
// 推导在沙盒显示值得之后进行。
//
// 用法：--kernel fdct-loeffler-sandbox
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace ImgCs.Benchmarks;

internal static class FdctLoefflerSandboxProbe
{
    private const int ConstBits = 13;

    public static int Run()
    {
        if (!Avx2.IsSupported)
        {
            Console.WriteLine("需要 AVX2");
            return 1;
        }

        const int blocks = 4096;
        var input = new int[blocks * 64];
        var scratch = new int[64];
        var rng = new Random(12345);
        for (var i = 0; i < input.Length; i++) input[i] = rng.Next(-128, 128);

        // 预热 + 24 轮交替（偶数矩阵法先、奇数蝶形先，抵消顺序效应）
        double matrixBest = double.MaxValue, butterflyBest = double.MaxValue;
        for (var round = 0; round < 24; round++)
        {
            if (round % 2 == 0)
            {
                matrixBest = Math.Min(matrixBest, RunMatrix(input, blocks));
                butterflyBest = Math.Min(butterflyBest, RunButterfly(input, blocks));
            }
            else
            {
                butterflyBest = Math.Min(butterflyBest, RunButterfly(input, blocks));
                matrixBest = Math.Min(matrixBest, RunMatrix(input, blocks));
            }
        }

        // 末 6 轮中位口径太重，这里 min-of-24 已足够区分 15% 级差异
        Console.WriteLine($"矩阵法两趟（无量化）: {matrixBest,8:F3} ms / {blocks} 块");
        Console.WriteLine($"蝶形网络两趟（同指令族）: {butterflyBest,8:F3} ms / {blocks} 块");
        Console.WriteLine($"蝶形/矩阵比值: {butterflyBest / matrixBest:F3}");

        // 正确性参考：蝶形网络数学上不是 FDCT，此处只打印量级确认无 NaN/溢出
        var check = new int[64];
        Array.Copy(input, check, 64);
        Console.WriteLine($"（蝶形网络输出仅作量级参考：{RunButterflyOnce(check)}）");
        return 0;
    }

    private static double RunMatrix(int[] input, int blocks)
    {
        var watch = Stopwatch.StartNew();
        var scratch = new int[64];
        var m = MatrixRowsCache;
        for (var b = 0; b < blocks; b++)
        {
            var block = input.AsSpan(b * 64, 64);
            ref var blockRef = ref MemoryMarshal.GetArrayDataReference(input);
            ref var scratchRef = ref MemoryMarshal.GetArrayDataReference(scratch);
            for (var y = 0; y < 8; y++)
            {
                var rb = b * 64 + y * 8;
                var acc = Vector256.Multiply(Vector256.Create(System.Runtime.CompilerServices.Unsafe.Add(ref blockRef, rb)), m[0]);
                acc = Vector256.Add(acc, Vector256.Multiply(Vector256.Create(System.Runtime.CompilerServices.Unsafe.Add(ref blockRef, rb + 1)), m[1]));
                acc = Vector256.Add(acc, Vector256.Multiply(Vector256.Create(System.Runtime.CompilerServices.Unsafe.Add(ref blockRef, rb + 2)), m[2]));
                acc = Vector256.Add(acc, Vector256.Multiply(Vector256.Create(System.Runtime.CompilerServices.Unsafe.Add(ref blockRef, rb + 3)), m[3]));
                acc = Vector256.Add(acc, Vector256.Multiply(Vector256.Create(System.Runtime.CompilerServices.Unsafe.Add(ref blockRef, rb + 4)), m[4]));
                acc = Vector256.Add(acc, Vector256.Multiply(Vector256.Create(System.Runtime.CompilerServices.Unsafe.Add(ref blockRef, rb + 5)), m[5]));
                acc = Vector256.Add(acc, Vector256.Multiply(Vector256.Create(System.Runtime.CompilerServices.Unsafe.Add(ref blockRef, rb + 6)), m[6]));
                acc = Vector256.Add(acc, Vector256.Multiply(Vector256.Create(System.Runtime.CompilerServices.Unsafe.Add(ref blockRef, rb + 7)), m[7]));
                var rounded = Vector256.ShiftRightArithmetic(Vector256.Add(acc, Vector256.Create(1 << 13)), 14);
                Vector256.StoreUnsafe(rounded, ref System.Runtime.CompilerServices.Unsafe.Add(ref scratchRef, y * 8));
            }

            var s0 = Vector256.Create<int>(scratch.AsSpan(0, 8));
            var s1 = Vector256.Create<int>(scratch.AsSpan(8, 8));
            var s2 = Vector256.Create<int>(scratch.AsSpan(16, 8));
            var s3 = Vector256.Create<int>(scratch.AsSpan(24, 8));
            var s4 = Vector256.Create<int>(scratch.AsSpan(32, 8));
            var s5 = Vector256.Create<int>(scratch.AsSpan(40, 8));
            var s6 = Vector256.Create<int>(scratch.AsSpan(48, 8));
            var s7 = Vector256.Create<int>(scratch.AsSpan(56, 8));
            var matrix = MatrixValues();
            for (var v = 0; v < 8; v++)
            {
                // 二趟是标量广播乘（与生产 TransformInt32Shared 同形态）：Matrix[u*8+v] 广播
                var acc = Vector256.Multiply(s0, Vector256.Create(matrix[v]));
                acc = Vector256.Add(acc, Vector256.Multiply(s1, Vector256.Create(matrix[8 + v])));
                acc = Vector256.Add(acc, Vector256.Multiply(s2, Vector256.Create(matrix[16 + v])));
                acc = Vector256.Add(acc, Vector256.Multiply(s3, Vector256.Create(matrix[24 + v])));
                acc = Vector256.Add(acc, Vector256.Multiply(s4, Vector256.Create(matrix[32 + v])));
                acc = Vector256.Add(acc, Vector256.Multiply(s5, Vector256.Create(matrix[40 + v])));
                acc = Vector256.Add(acc, Vector256.Multiply(s6, Vector256.Create(matrix[48 + v])));
                acc = Vector256.Add(acc, Vector256.Multiply(s7, Vector256.Create(matrix[56 + v])));
                Vector256.StoreUnsafe(
                    Vector256.ShiftRightArithmetic(Vector256.Add(acc, Vector256.Create(1 << 19)), 20),
                    ref System.Runtime.CompilerServices.Unsafe.Add(ref blockRef, b * 64 + v * 8));
            }
        }

        watch.Stop();
        return watch.Elapsed.TotalMilliseconds;
    }

    private static double RunButterfly(int[] input, int blocks)
    {
        var watch = Stopwatch.StartNew();
        var work = new int[64];
        Span<Vector256<int>> v = stackalloc Vector256<int>[8];
        for (var b = 0; b < blocks; b++)
        {
            var rows = MemoryMarshal.Cast<int, Vector256<int>>(input.AsSpan(b * 64, 64));
            for (var r = 0; r < 8; r++) v[r] = rows[r];
            Butterflies(v, ConstBits - 2);
            Transpose(v);
            Butterflies(v, 0);
            Transpose(v);
        }

        watch.Stop();
        return watch.Elapsed.TotalMilliseconds;
    }

    private static string RunButterflyOnce(int[] block)
    {
        Span<Vector256<int>> v = stackalloc Vector256<int>[8];
        var rows = MemoryMarshal.Cast<int, Vector256<int>>(block);
        for (var r = 0; r < 8; r++) v[r] = rows[r];
        Butterflies(v, ConstBits - 2);
        Transpose(v);
        Butterflies(v, 0);
        Transpose(v);
        var sample = v[0].GetElement(0);
        return $"v[0][0]={sample}";
    }

    private static readonly Vector256<int>[] MatrixRowsCache = BuildMatrixRowsCache();

    private static Vector256<int>[] BuildMatrixRowsCache()
    {
        var rows = new Vector256<int>[8];
        for (var i = 0; i < 8; i++) rows[i] = Vector256.Create<int>(MatrixValues().Slice(i * 8, 8));
        return rows;
    }

    private static ReadOnlySpan<int> MatrixValues()
    {
        ReadOnlySpan<int> all =
        [
            46341, 64277, 60547, 54491, 46341, 36410, 25080, 12785,
            46341, 54491, 25080, -12785, -46341, -64277, -60547, -36410,
            46341, 36410, -25080, -64277, -46341, 12785, 60547, 54491,
            46341, 12785, -60547, -36410, 46341, 54491, -25080, -64277,
            46341, -12785, -60547, 36410, 46341, -54491, -25080, 64277,
            46341, -36410, -25080, 64277, -46341, -12785, 60547, -54491,
            46341, -54491, 25080, 12785, -46341, 64277, -60547, 36410,
            46341, -64277, 60547, -54491, 46341, -36410, 25080, -12785,
        ];
        return all;
    }

    private static void Butterflies(Span<Vector256<int>> v, int descaleShift)
    {
        var c0541 = Vector256.Create(4433);
        var c0765 = Vector256.Create(6270);
        var c1847 = Vector256.Create(15137);
        var c1175 = Vector256.Create(9633);
        var c0298 = Vector256.Create(2446);
        var c2053 = Vector256.Create(16819);
        var c3072 = Vector256.Create(25172);
        var c1501 = Vector256.Create(12299);
        var c0899 = Vector256.Create(7373);
        var c2562 = Vector256.Create(20995);
        var c1961 = Vector256.Create(16069);
        var c0390 = Vector256.Create(3196);

        var f0 = v[0];
        var f1 = v[1];
        var f2 = v[2];
        var f3 = v[3];
        var f4 = v[4];
        var f5 = v[5];
        var f6 = v[6];
        var f7 = v[7];

        var z1 = (f2 + f6) * c0541;
        var tmp2 = z1 + f6 * -c1847;
        var tmp3 = z1 + f2 * c0765;
        var tmp0 = (f0 + f4) << ConstBits;
        var tmp1 = (f0 - f4) << ConstBits;
        var tmp10 = tmp0 + tmp3;
        var tmp13 = tmp0 - tmp3;
        var tmp11 = tmp1 + tmp2;
        var tmp12 = tmp1 - tmp2;

        var t0 = f7;
        var t1 = f5;
        var t2 = f3;
        var t3 = f1;
        var u1 = t0 + t3;
        var u2 = t1 + t2;
        var u3 = t0 + t2;
        var u4 = t1 + t3;
        var u5 = (u3 + u4) * c1175;

        t0 *= c0298;
        t1 *= c2053;
        t2 *= c3072;
        t3 *= c1501;
        u1 *= -c0899;
        u2 *= -c2562;
        u3 *= -c1961;
        u4 *= -c0390;
        u3 += u5;
        u4 += u5;
        t0 += u1 + u3;
        t1 += u2 + u4;
        t2 += u2 + u3;
        t3 += u1 + u4;

        if (descaleShift > 0)
        {
            v[0] = Descale(tmp10 + t3, descaleShift);
            v[7] = Descale(tmp10 - t3, descaleShift);
            v[1] = Descale(tmp11 + t2, descaleShift);
            v[6] = Descale(tmp11 - t2, descaleShift);
            v[2] = Descale(tmp12 + t1, descaleShift);
            v[5] = Descale(tmp12 - t1, descaleShift);
            v[3] = Descale(tmp13 + t0, descaleShift);
            v[4] = Descale(tmp13 - t0, descaleShift);
        }
        else
        {
            v[0] = tmp10 + t3;
            v[7] = tmp10 - t3;
            v[1] = tmp11 + t2;
            v[6] = tmp11 - t2;
            v[2] = tmp12 + t1;
            v[5] = tmp12 - t1;
            v[3] = tmp13 + t0;
            v[4] = tmp13 - t0;
        }
    }

    private static Vector256<int> Descale(Vector256<int> value, int shift)
        => Vector256.ShiftRightArithmetic(value + Vector256.Create(1 << (shift - 1)), shift);

    private static void Transpose(Span<Vector256<int>> m)
    {
        var t0 = Avx2.UnpackLow(m[0], m[1]);
        var t1 = Avx2.UnpackHigh(m[0], m[1]);
        var t2 = Avx2.UnpackLow(m[2], m[3]);
        var t3 = Avx2.UnpackHigh(m[2], m[3]);
        var t4 = Avx2.UnpackLow(m[4], m[5]);
        var t5 = Avx2.UnpackHigh(m[4], m[5]);
        var t6 = Avx2.UnpackLow(m[6], m[7]);
        var t7 = Avx2.UnpackHigh(m[6], m[7]);

        var u0 = Avx.UnpackLow(t0.AsDouble(), t2.AsDouble()).AsInt32();
        var u1 = Avx.UnpackHigh(t0.AsDouble(), t2.AsDouble()).AsInt32();
        var u2 = Avx.UnpackLow(t1.AsDouble(), t3.AsDouble()).AsInt32();
        var u3 = Avx.UnpackHigh(t1.AsDouble(), t3.AsDouble()).AsInt32();
        var u4 = Avx.UnpackLow(t4.AsDouble(), t6.AsDouble()).AsInt32();
        var u5 = Avx.UnpackHigh(t4.AsDouble(), t6.AsDouble()).AsInt32();
        var u6 = Avx.UnpackLow(t5.AsDouble(), t7.AsDouble()).AsInt32();
        var u7 = Avx.UnpackHigh(t5.AsDouble(), t7.AsDouble()).AsInt32();

        m[0] = Vector256.Create(u0.GetLower(), u4.GetLower());
        m[1] = Vector256.Create(u1.GetLower(), u5.GetLower());
        m[2] = Vector256.Create(u2.GetLower(), u6.GetLower());
        m[3] = Vector256.Create(u3.GetLower(), u7.GetLower());
        m[4] = Vector256.Create(u0.GetUpper(), u4.GetUpper());
        m[5] = Vector256.Create(u1.GetUpper(), u5.GetUpper());
        m[6] = Vector256.Create(u2.GetUpper(), u6.GetUpper());
        m[7] = Vector256.Create(u3.GetUpper(), u7.GetUpper());
    }
}
