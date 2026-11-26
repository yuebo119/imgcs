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

        // 数值对比：矩阵法 >>34 后是像素域 DCT；AAN 两趟 >>26 后是 4 倍，再 >>2
        long maxDiff = 0;
        double sumSq = 0;
        long cnt = 0;
        for (var i = 0; i < matOut.Length; i++)
        {
            var a = matOut[i];
            var v = aanOut[i] >> 2; // AAN 输出是 4 倍
            var d = Math.Abs(a - v);
            if (d > maxDiff) maxDiff = d;
            sumSq += (double)d * d;
            cnt++;
        }

        var rmse = Math.Sqrt(sumSq / cnt);
        Console.WriteLine($"块 {blocks} | 矩阵法 vs AAN：最大差 {maxDiff} | RMSE {rmse:F3}");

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

    private static void AanTransform(ReadOnlySpan<int> input, Span<int> output)
    {
        Span<Vector256<int>> v = stackalloc Vector256<int>[8];
        for (var r = 0; r < 8; r++) v[r] = Vector256.Create<int>(input.Slice(r * 8, 8));

        AanPass(v);
        Transpose(v);
        AanPass(v);
        Transpose(v);

        for (var r = 0; r < 8; r++)
        {
            ref var dst = ref MemoryMarshal.GetReference(output.Slice(r * 8, 8));
            v[r].StoreUnsafe(ref dst);
        }
    }

    /// <summary>一趟 AAN：对 v[0..7]（每个 8 lane = 8 列）做 8 点蝶形。</summary>
    private static void AanPass(Span<Vector256<int>> v)
    {
        var s0 = Vector256.Add(v[0], v[7]);
        var s1 = Vector256.Add(v[1], v[6]);
        var s2 = Vector256.Add(v[2], v[5]);
        var s3 = Vector256.Add(v[3], v[4]);
        var o0 = Vector256.Subtract(v[0], v[7]);
        var o1 = Vector256.Subtract(v[1], v[6]);
        var o2 = Vector256.Subtract(v[2], v[5]);
        var o3 = Vector256.Subtract(v[3], v[4]);

        // 偶数 4 点
        var e0 = Vector256.Add(s0, s3);
        var e1 = Vector256.Add(s1, s2);
        var e2 = Vector256.Subtract(s1, s2);
        var e3 = Vector256.Subtract(s0, s3);

        var f0 = Vector256.Multiply(Vector256.Add(e0, e1), Vector256.Create(C4));
        var f4 = Vector256.Multiply(Vector256.Subtract(e0, e1), Vector256.Create(C4));
        var f2 = Vector256.Add(Vector256.Multiply(e2, Vector256.Create(C6)), Vector256.Multiply(e3, Vector256.Create(C2)));
        var f6 = Vector256.Subtract(Vector256.Multiply(e3, Vector256.Create(C6)), Vector256.Multiply(e2, Vector256.Create(C2)));

        // 奇数 4 点
        var f1 = Vector256.Add(
            Vector256.Add(Vector256.Multiply(o0, Vector256.Create(C1)), Vector256.Multiply(o1, Vector256.Create(C3))),
            Vector256.Add(Vector256.Multiply(o2, Vector256.Create(C5)), Vector256.Multiply(o3, Vector256.Create(C7))));
        var f3 = Vector256.Subtract(
            Vector256.Subtract(Vector256.Multiply(o0, Vector256.Create(C3)), Vector256.Multiply(o1, Vector256.Create(C7))),
            Vector256.Add(Vector256.Multiply(o2, Vector256.Create(C1)), Vector256.Multiply(o3, Vector256.Create(C5))));
        var f5 = Vector256.Add(
            Vector256.Subtract(Vector256.Multiply(o0, Vector256.Create(C5)), Vector256.Multiply(o1, Vector256.Create(C1))),
            Vector256.Add(Vector256.Multiply(o2, Vector256.Create(C7)), Vector256.Multiply(o3, Vector256.Create(C3))));
        var f7 = Vector256.Subtract(
            Vector256.Subtract(Vector256.Multiply(o0, Vector256.Create(C7)), Vector256.Multiply(o1, Vector256.Create(C5))),
            Vector256.Subtract(Vector256.Multiply(o2, Vector256.Create(C3)), Vector256.Multiply(o3, Vector256.Create(C1))));

        v[0] = Vector256.ShiftRightArithmetic(f0, CB);
        v[1] = Vector256.ShiftRightArithmetic(f1, CB);
        v[2] = Vector256.ShiftRightArithmetic(f2, CB);
        v[3] = Vector256.ShiftRightArithmetic(f3, CB);
        v[4] = Vector256.ShiftRightArithmetic(f4, CB);
        v[5] = Vector256.ShiftRightArithmetic(f5, CB);
        v[6] = Vector256.ShiftRightArithmetic(f6, CB);
        v[7] = Vector256.ShiftRightArithmetic(f7, CB);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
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
