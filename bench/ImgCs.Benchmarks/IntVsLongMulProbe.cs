// 32 位 vs 64 位整数向量乘加吞吐对比（2026-11-26）。
//
// 硬约束：AVX2 没有 64 位整数向量乘法（vpmullq 需 AVX512DQ）。.NET 的 Vector256<long>.Multiply
// 在无 AVX512DQ 时走软件回退（多次 32 位乘法拼进位），且 lane 从 8 降到 4。
//
// 用法：--kernel int-vs-long-mul [迭代次数]
using System.Diagnostics;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace ImgCs.Benchmarks;

internal static class IntVsLongMulProbe
{
    private static Vector256<int> _sink32;
    private static Vector256<long> _sink64;

    public static int Run(string? arg)
    {
        var iters = arg is not null && int.TryParse(arg, out var n) ? n : 4_000_000;
        var a32 = Vector256.Create(3);
        var b32 = Vector256.Create(7);
        var a64 = Vector256.Create(3L);
        var b64 = Vector256.Create(7L);

        Console.WriteLine($"AVX2={Avx2.IsSupported} AVX512DQ={Avx512DQ.IsSupported}（vpmullq 依赖 AVX512DQ）");

        // 预热
        for (var i = 0; i < 1000; i++)
        {
            _sink32 = Vector256.Add(_sink32, Vector256.Multiply(a32, b32));
            _sink64 = Vector256.Add(_sink64, Vector256.Multiply(a64, b64));
        }

        var samples32 = new List<double>();
        var samples64 = new List<double>();
        var longIters = iters * 2; // lane 减半：相同标量工作量要跑两倍迭代
        for (var round = 0; round < 24; round++)
        {
            foreach (var useLong in new[] { false, true })
            {
                var watch = Stopwatch.StartNew();
                if (useLong)
                {
                    var acc = Vector256<long>.Zero;
                    for (var i = 0; i < longIters; i++) acc = Vector256.Add(acc, Vector256.Multiply(a64, b64));
                    _sink64 = acc;
                }
                else
                {
                    var acc = Vector256<int>.Zero;
                    for (var i = 0; i < iters; i++) acc = Vector256.Add(acc, Vector256.Multiply(a32, b32));
                    _sink32 = acc;
                }

                watch.Stop();
                if (round < 18) continue;
                (useLong ? samples64 : samples32).Add(watch.Elapsed.TotalMilliseconds);
            }
        }

        var t32 = samples32.Min();
        var t64 = samples64.Min();
        Console.WriteLine($"等标量工作量（{iters * 8} 个乘加元素）：Vector256<int> 8 lane {t32:F2} ms | Vector256<long> 4 lane {t64:F2} ms | long/int {t64 / t32:F2}（>1 表示 long 更慢）");
        Console.WriteLine($"sink 防消除：{_sink32.GetElement(0)} / {_sink64.GetElement(0)}");
        return 0;
    }
}
