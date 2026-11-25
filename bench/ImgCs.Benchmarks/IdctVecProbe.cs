// IDCT 列向量化回归入口（2026-11-25）。
//
// 生产实现：src/ImgCs.Codecs.Jpeg/Kernels/IdctVector.cs（8 列并行，Vector256 通道 = 矩阵列）。
// 本条与台账 BL-1 的「8 块并行（通道 = 块序号）」不是同一维度：这里并行的是矩阵的 8 列，
// 它们的蝶形数据依赖完全相同，属于纯数据并行。
//
// 本探针锁定两件事：①与标量 FastIdct 逐字节一致；②段级加速比 ≥1.3×（阶段 2 准入门槛）。
// 保留为回归入口：改 IdctVector 或 FastIdct 后跑一次。
//
// 用法：--kernel idct-vec [块数]
using System.Diagnostics;
using ImgCs.Codecs.Jpeg.Kernels;

namespace ImgCs.Benchmarks;

internal static class IdctVecProbe
{
    public static int Run(string? arg)
    {
        if (!IdctVector.IsSupported)
        {
            Console.WriteLine("本机不支持 AVX2，生产走标量 FastIdct（正确性由标量路径与测试覆盖）");
            return 0;
        }

        var blocks = arg is not null && int.TryParse(arg, out var n) ? n : 4096;

        // 真实密度形态：DC + 3–20 个 AC 非零（与 PhotoLike 的 Y 块分布同量级）
        var coefficients = new int[blocks * 64];
        var random = new Random(0xBEEF);
        for (var b = 0; b < blocks; b++)
        {
            var block = coefficients.AsSpan(b * 64, 64);
            block.Clear();
            block[0] = random.Next(-1024, 1024);
            var nonzero = random.Next(3, 20);
            for (var i = 0; i < nonzero; i++) block[random.Next(1, 64)] = random.Next(-256, 256);
        }

        var scalarOutput = new byte[blocks * 64];
        var vectorOutput = new byte[blocks * 64];
        Span<int> scratch = stackalloc int[64];

        for (var b = 0; b < blocks; b++)
        {
            FastIdct.Transform(coefficients.AsSpan(b * 64, 64), scratch, scalarOutput.AsSpan(b * 64, 64), 0, 8);
            IdctVector.Transform(coefficients.AsSpan(b * 64, 64), vectorOutput.AsSpan(b * 64, 64), 0, 8);
        }

        var mismatches = 0;
        var first = -1;
        for (var i = 0; i < scalarOutput.Length; i++)
        {
            if (scalarOutput[i] == vectorOutput[i]) continue;
            mismatches++;
            if (first < 0) first = i;
        }

        Console.WriteLine($"块 {blocks} | 逐字节差异 {mismatches}" +
            (mismatches > 0 ? $"（首个 {first}：标量 {scalarOutput[first]} / 向量 {vectorOutput[first]}）" : "（一致）"));

        // 同进程交替 A/B：24 轮取末 6 轮最小
        var scalarSamples = new List<double>();
        var vectorSamples = new List<double>();
        for (var round = 0; round < 24; round++)
        {
            foreach (var useVector in new[] { false, true })
            {
                var watch = Stopwatch.StartNew();
                if (useVector)
                {
                    for (var b = 0; b < blocks; b++) IdctVector.Transform(coefficients.AsSpan(b * 64, 64), vectorOutput.AsSpan(b * 64, 64), 0, 8);
                }
                else
                {
                    for (var b = 0; b < blocks; b++) FastIdct.Transform(coefficients.AsSpan(b * 64, 64), scratch, scalarOutput.AsSpan(b * 64, 64), 0, 8);
                }

                watch.Stop();
                if (round < 18) continue;
                (useVector ? vectorSamples : scalarSamples).Add(watch.Elapsed.TotalMilliseconds);
            }
        }

        var scalar = scalarSamples.Min();
        var vector = vectorSamples.Min();
        Console.WriteLine($"标量 FastIdct {scalar:F3} ms | 向量 8 列 {vector:F3} ms | 加速 {scalar / vector:F2}x（{blocks / scalar * 1000:F0} 对 {blocks / vector * 1000:F0} 块/秒）");
        return mismatches == 0 && scalar / vector >= 1.3 ? 0 : 1;
    }
}
