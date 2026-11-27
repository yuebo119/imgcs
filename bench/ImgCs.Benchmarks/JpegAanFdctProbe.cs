// AAN 8 列并行 FDCT 沙盒（2026-11-26）。
//
// 背景：Loeffler 正向蝶形已证不可行（BL-69）：转置需矩阵求逆，det ≈ -1.34e8，定点下 6 次除法。
// AAN 的区别在于其旋转矩阵正交（偶数 2x2 det = -1、奇数 4x4 行正交、det = ±1），
// 转置即逆，无需求除。此前 BL-32 测的是标量 AAN（0.51×，失败于无法向量化），
// 8 列并行版未测过。
//
// 本探针：Vector256<int> 8 lane = 8 列，两趟蝶形 + 中间转置，与矩阵法对比。
// 用法：--kernel jpeg-fdct-aan [块数]
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using ImgCs.Codecs.Jpeg.Kernels;

namespace ImgCs.Benchmarks;

internal static class JpegAanFdctProbe
{
    // cos(k*pi/16) 的 13 位定点
    private const int C1 = 8038;  // cos(pi/16)
    private const int C2 = 7568;  // cos(2pi/16)
    private const int C3 = 6811;  // cos(3pi/16)
    private const int C4 = 5793;  // cos(4pi/16) = 1/sqrt2
    private const int C5 = 4551;
    private const int C6 = 3135;
    private const int C7 = 1598;
    private const int CB = 13;

    // 移位分组：蝶形每维尺度恰为 2（已由浮点脉冲验证：aan/DCT 比值恒为 2.0），
    // 故两趟共 2^26 放大，最终 >>28 得 DCT 真值。中间保留 PASS1_BITS=2 位小数以免二次截断。
    private const int Pass1Shift = CB - 2; // 11
    private const int Pass2Shift = CB + 2 + 2; // 17

    // 常量向量提到静态字段：原实现每次蝶形都 Vector256.Create(Cx)，每块 14 次广播
    private static readonly Vector256<int> VC1 = Vector256.Create(C1);
    private static readonly Vector256<int> VC2 = Vector256.Create(C2);
    private static readonly Vector256<int> VC3 = Vector256.Create(C3);
    private static readonly Vector256<int> VC4 = Vector256.Create(C4);
    private static readonly Vector256<int> VC5 = Vector256.Create(C5);
    private static readonly Vector256<int> VC6 = Vector256.Create(C6);
    private static readonly Vector256<int> VC7 = Vector256.Create(C7);

    public static int Run(string? arg)
    {
        if (!Avx2.IsSupported)
        {
            Console.WriteLine("本机不支持 AVX2，跳过");
            return 0;
        }

        var blocks = arg is not null && int.TryParse(arg, out var n) ? n : 4096;
        var pixels = new int[blocks * 64];
        var random = new Random(0xBEEF);
        for (var i = 0; i < pixels.Length; i++) pixels[i] = random.Next(-128, 128);

        // 量化表全 1，方便对比系数
        var quant = new byte[64];
        for (var i = 0; i < 64; i++) quant[i] = 1;

        var matOut = new int[blocks * 64];
        var aanOut = new int[blocks * 64];
        var block = new int[64];
        var scratchArr = new int[128];

        // 矩阵法
        for (var b = 0; b < blocks; b++)
        {
            pixels.AsSpan(b * 64, 64).CopyTo(block);
            ForwardDct.Transform(block, scratchArr, quant);
            block.CopyTo(matOut, b * 64);
        }

        // AAN 8 列并行
        for (var b = 0; b < blocks; b++)
        {
            AanTransform(pixels.AsSpan(b * 64, 64), aanOut.AsSpan(b * 64, 64));
        }

        // 数值对比：两趟移位已归一到「DCT 真值」，与矩阵法 >>34 后的系数直接比
        long maxDiff = 0;
        double sumSq = 0;
        long cnt = 0;
        for (var i = 0; i < matOut.Length; i++)
        {
            var a = matOut[i];
            var v = aanOut[i];
            var d = Math.Abs(a - v);
            if (d > maxDiff) maxDiff = d;
            sumSq += (double)d * d;
            cnt++;
        }

        var rmse = Math.Sqrt(sumSq / cnt);
        Console.WriteLine($"块 {blocks} | 矩阵法 vs AAN：最大差 {maxDiff} | RMSE {rmse:F3}");
        var first8 = new int[8];
        var mat8 = new int[8];
        var aan8 = new int[8];
        for (var i = 0; i < 8; i++)
        {
            first8[i] = pixels[i];
            mat8[i] = matOut[i];
            aan8[i] = aanOut[i];
        }

        Console.WriteLine($"  块0 输入 {string.Join(",", first8)}");
        Console.WriteLine($"  块0 矩阵 {string.Join(",", mat8)}");
        Console.WriteLine($"  块0 AAN  {string.Join(",", aan8)}");
        var bad = new List<string>();
        for (var i = 0; i < 64; i++)
        {
            if (Math.Abs(matOut[i] - aanOut[i]) > 3) bad.Add($"[{i / 8},{i % 8}]={matOut[i]}/{aanOut[i]}");
        }

        Console.WriteLine($"  块0 差>3 的项（{bad.Count}/64）：{string.Join(" ", bad)}");

        // 同进程交替 24 轮取末 6 轮
        var matSamples = new List<double>();
        var aanSamples = new List<double>();
        for (var round = 0; round < 24; round++)
        {
            foreach (var useAan in new[] { false, true })
            {
                var watch = Stopwatch.StartNew();
                if (useAan)
                {
                    for (var b = 0; b < blocks; b++) AanTransform(pixels.AsSpan(b * 64, 64), aanOut.AsSpan(b * 64, 64));
                }
                else
                {
                    for (var b = 0; b < blocks; b++)
                    {
                        pixels.AsSpan(b * 64, 64).CopyTo(block);
                        ForwardDct.Transform(block, scratchArr, quant);
                        block.CopyTo(matOut, b * 64);
                    }
                }

                watch.Stop();
                if (round < 18) continue;
                (useAan ? aanSamples : matSamples).Add(watch.Elapsed.TotalMilliseconds);
            }
        }

        var m = matSamples.Min();
        var a2 = aanSamples.Min();
        Console.WriteLine($"矩阵法 {m:F3} ms | AAN 8 列并行 {a2:F3} ms | AAN/矩阵 {a2 / m:F3}（<1 表示 AAN 更快）");
        return 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void AanTransform(ReadOnlySpan<int> input, Span<int> output)
    {
        var a0 = Vector256.Create<int>(input[..8]);
        var a1 = Vector256.Create<int>(input.Slice(8, 8));
        var a2 = Vector256.Create<int>(input.Slice(16, 8));
        var a3 = Vector256.Create<int>(input.Slice(24, 8));
        var a4 = Vector256.Create<int>(input.Slice(32, 8));
        var a5 = Vector256.Create<int>(input.Slice(40, 8));
        var a6 = Vector256.Create<int>(input.Slice(48, 8));
        var a7 = Vector256.Create<int>(input.Slice(56, 8));

        // 第一趟
        var p1s0 = Vector256.Add(a0, a7); var p1s1 = Vector256.Add(a1, a6);
        var p1s2 = Vector256.Add(a2, a5); var p1s3 = Vector256.Add(a3, a4);
        var p1o0 = Vector256.Subtract(a0, a7); var p1o1 = Vector256.Subtract(a1, a6);
        var p1o2 = Vector256.Subtract(a2, a5); var p1o3 = Vector256.Subtract(a3, a4);
        var p1e0 = Vector256.Add(p1s0, p1s3); var p1e1 = Vector256.Add(p1s1, p1s2);
        var p1e2 = Vector256.Subtract(p1s1, p1s2); var p1e3 = Vector256.Subtract(p1s0, p1s3);
        a0 = Vector256.ShiftRightArithmetic(Vector256.Multiply(Vector256.Add(p1e0, p1e1), VC4), Pass1Shift);
        a4 = Vector256.ShiftRightArithmetic(Vector256.Multiply(Vector256.Subtract(p1e0, p1e1), VC4), Pass1Shift);
        a2 = Vector256.ShiftRightArithmetic(Vector256.Add(Vector256.Multiply(p1e2, VC6), Vector256.Multiply(p1e3, VC2)), Pass1Shift);
        a6 = Vector256.ShiftRightArithmetic(Vector256.Subtract(Vector256.Multiply(p1e3, VC6), Vector256.Multiply(p1e2, VC2)), Pass1Shift);
        a1 = Vector256.ShiftRightArithmetic(Vector256.Add(Vector256.Add(Vector256.Multiply(p1o0, VC1), Vector256.Multiply(p1o1, VC3)), Vector256.Add(Vector256.Multiply(p1o2, VC5), Vector256.Multiply(p1o3, VC7))), Pass1Shift);
        a3 = Vector256.ShiftRightArithmetic(Vector256.Subtract(Vector256.Subtract(Vector256.Multiply(p1o0, VC3), Vector256.Multiply(p1o1, VC7)), Vector256.Add(Vector256.Multiply(p1o2, VC1), Vector256.Multiply(p1o3, VC5))), Pass1Shift);
        a5 = Vector256.ShiftRightArithmetic(Vector256.Add(Vector256.Subtract(Vector256.Multiply(p1o0, VC5), Vector256.Multiply(p1o1, VC1)), Vector256.Add(Vector256.Multiply(p1o2, VC7), Vector256.Multiply(p1o3, VC3))), Pass1Shift);
        a7 = Vector256.ShiftRightArithmetic(Vector256.Add(Vector256.Subtract(Vector256.Multiply(p1o0, VC7), Vector256.Multiply(p1o1, VC5)), Vector256.Subtract(Vector256.Multiply(p1o2, VC3), Vector256.Multiply(p1o3, VC1))), Pass1Shift);

        (a0, a1, a2, a3, a4, a5, a6, a7) = Transpose8(a0, a1, a2, a3, a4, a5, a6, a7);

        // 第二趟
        var p2s0 = Vector256.Add(a0, a7); var p2s1 = Vector256.Add(a1, a6);
        var p2s2 = Vector256.Add(a2, a5); var p2s3 = Vector256.Add(a3, a4);
        var p2o0 = Vector256.Subtract(a0, a7); var p2o1 = Vector256.Subtract(a1, a6);
        var p2o2 = Vector256.Subtract(a2, a5); var p2o3 = Vector256.Subtract(a3, a4);
        var p2e0 = Vector256.Add(p2s0, p2s3); var p2e1 = Vector256.Add(p2s1, p2s2);
        var p2e2 = Vector256.Subtract(p2s1, p2s2); var p2e3 = Vector256.Subtract(p2s0, p2s3);
        a0 = Vector256.ShiftRightArithmetic(Vector256.Multiply(Vector256.Add(p2e0, p2e1), VC4), Pass2Shift);
        a4 = Vector256.ShiftRightArithmetic(Vector256.Multiply(Vector256.Subtract(p2e0, p2e1), VC4), Pass2Shift);
        a2 = Vector256.ShiftRightArithmetic(Vector256.Add(Vector256.Multiply(p2e2, VC6), Vector256.Multiply(p2e3, VC2)), Pass2Shift);
        a6 = Vector256.ShiftRightArithmetic(Vector256.Subtract(Vector256.Multiply(p2e3, VC6), Vector256.Multiply(p2e2, VC2)), Pass2Shift);
        a1 = Vector256.ShiftRightArithmetic(Vector256.Add(Vector256.Add(Vector256.Multiply(p2o0, VC1), Vector256.Multiply(p2o1, VC3)), Vector256.Add(Vector256.Multiply(p2o2, VC5), Vector256.Multiply(p2o3, VC7))), Pass2Shift);
        a3 = Vector256.ShiftRightArithmetic(Vector256.Subtract(Vector256.Subtract(Vector256.Multiply(p2o0, VC3), Vector256.Multiply(p2o1, VC7)), Vector256.Add(Vector256.Multiply(p2o2, VC1), Vector256.Multiply(p2o3, VC5))), Pass2Shift);
        a5 = Vector256.ShiftRightArithmetic(Vector256.Add(Vector256.Subtract(Vector256.Multiply(p2o0, VC5), Vector256.Multiply(p2o1, VC1)), Vector256.Add(Vector256.Multiply(p2o2, VC7), Vector256.Multiply(p2o3, VC3))), Pass2Shift);
        a7 = Vector256.ShiftRightArithmetic(Vector256.Add(Vector256.Subtract(Vector256.Multiply(p2o0, VC7), Vector256.Multiply(p2o1, VC5)), Vector256.Subtract(Vector256.Multiply(p2o2, VC3), Vector256.Multiply(p2o3, VC1))), Pass2Shift);

        (a0, a1, a2, a3, a4, a5, a6, a7) = Transpose8(a0, a1, a2, a3, a4, a5, a6, a7);

        a0.StoreUnsafe(ref MemoryMarshal.GetReference(output[..8]));
        a1.StoreUnsafe(ref MemoryMarshal.GetReference(output.Slice(8, 8)));
        a2.StoreUnsafe(ref MemoryMarshal.GetReference(output.Slice(16, 8)));
        a3.StoreUnsafe(ref MemoryMarshal.GetReference(output.Slice(24, 8)));
        a4.StoreUnsafe(ref MemoryMarshal.GetReference(output.Slice(32, 8)));
        a5.StoreUnsafe(ref MemoryMarshal.GetReference(output.Slice(40, 8)));
        a6.StoreUnsafe(ref MemoryMarshal.GetReference(output.Slice(48, 8)));
        a7.StoreUnsafe(ref MemoryMarshal.GetReference(output.Slice(56, 8)));
    }

    /// <summary>8×8 int32 转置（返回值版，避免 Span 或 ref 参数迫使向量驻留栈内存）。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static (Vector256<int>, Vector256<int>, Vector256<int>, Vector256<int>,
                    Vector256<int>, Vector256<int>, Vector256<int>, Vector256<int>) Transpose8(
        Vector256<int> v0, Vector256<int> v1, Vector256<int> v2, Vector256<int> v3,
        Vector256<int> v4, Vector256<int> v5, Vector256<int> v6, Vector256<int> v7)
    {
        var t0 = Avx2.UnpackLow(v0, v1);
        var t1 = Avx2.UnpackHigh(v0, v1);
        var t2 = Avx2.UnpackLow(v2, v3);
        var t3 = Avx2.UnpackHigh(v2, v3);
        var t4 = Avx2.UnpackLow(v4, v5);
        var t5 = Avx2.UnpackHigh(v4, v5);
        var t6 = Avx2.UnpackLow(v6, v7);
        var t7 = Avx2.UnpackHigh(v6, v7);

        var u0 = Avx.UnpackLow(t0.AsDouble(), t2.AsDouble()).AsInt32();
        var u1 = Avx.UnpackHigh(t0.AsDouble(), t2.AsDouble()).AsInt32();
        var u2 = Avx.UnpackLow(t1.AsDouble(), t3.AsDouble()).AsInt32();
        var u3 = Avx.UnpackHigh(t1.AsDouble(), t3.AsDouble()).AsInt32();
        var u4 = Avx.UnpackLow(t4.AsDouble(), t6.AsDouble()).AsInt32();
        var u5 = Avx.UnpackHigh(t4.AsDouble(), t6.AsDouble()).AsInt32();
        var u6 = Avx.UnpackLow(t5.AsDouble(), t7.AsDouble()).AsInt32();
        var u7 = Avx.UnpackHigh(t5.AsDouble(), t7.AsDouble()).AsInt32();

        return (
            Vector256.Create(u0.GetLower(), u4.GetLower()),
            Vector256.Create(u1.GetLower(), u5.GetLower()),
            Vector256.Create(u2.GetLower(), u6.GetLower()),
            Vector256.Create(u3.GetLower(), u7.GetLower()),
            Vector256.Create(u0.GetUpper(), u4.GetUpper()),
            Vector256.Create(u1.GetUpper(), u5.GetUpper()),
            Vector256.Create(u2.GetUpper(), u6.GetUpper()),
            Vector256.Create(u3.GetUpper(), u7.GetUpper()));
    }

    /// <summary>8×8 int32 转置（全局部变量版，与 IdctVector.Transpose 同序）。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Transpose8(
        ref Vector256<int> v0, ref Vector256<int> v1, ref Vector256<int> v2, ref Vector256<int> v3,
        ref Vector256<int> v4, ref Vector256<int> v5, ref Vector256<int> v6, ref Vector256<int> v7)
    {
        var t0 = Avx2.UnpackLow(v0, v1);
        var t1 = Avx2.UnpackHigh(v0, v1);
        var t2 = Avx2.UnpackLow(v2, v3);
        var t3 = Avx2.UnpackHigh(v2, v3);
        var t4 = Avx2.UnpackLow(v4, v5);
        var t5 = Avx2.UnpackHigh(v4, v5);
        var t6 = Avx2.UnpackLow(v6, v7);
        var t7 = Avx2.UnpackHigh(v6, v7);

        var u0 = Avx.UnpackLow(t0.AsDouble(), t2.AsDouble()).AsInt32();
        var u1 = Avx.UnpackHigh(t0.AsDouble(), t2.AsDouble()).AsInt32();
        var u2 = Avx.UnpackLow(t1.AsDouble(), t3.AsDouble()).AsInt32();
        var u3 = Avx.UnpackHigh(t1.AsDouble(), t3.AsDouble()).AsInt32();
        var u4 = Avx.UnpackLow(t4.AsDouble(), t6.AsDouble()).AsInt32();
        var u5 = Avx.UnpackHigh(t4.AsDouble(), t6.AsDouble()).AsInt32();
        var u6 = Avx.UnpackLow(t5.AsDouble(), t7.AsDouble()).AsInt32();
        var u7 = Avx.UnpackHigh(t5.AsDouble(), t7.AsDouble()).AsInt32();

        v0 = Vector256.Create(u0.GetLower(), u4.GetLower());
        v1 = Vector256.Create(u1.GetLower(), u5.GetLower());
        v2 = Vector256.Create(u2.GetLower(), u6.GetLower());
        v3 = Vector256.Create(u3.GetLower(), u7.GetLower());
        v4 = Vector256.Create(u0.GetUpper(), u4.GetUpper());
        v5 = Vector256.Create(u1.GetUpper(), u5.GetUpper());
        v6 = Vector256.Create(u2.GetUpper(), u6.GetUpper());
        v7 = Vector256.Create(u3.GetUpper(), u7.GetUpper());
    }
}
