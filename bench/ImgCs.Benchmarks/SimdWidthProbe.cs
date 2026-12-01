// SIMD 宽度探针（D0-06）：同进程 ABBA 比较 Vector256 与 Vector512。
//
// 只回答目标硬件上的净收益，不以 IsSupported 代替性能证据。无 AVX-512F 时输出跳过原因。
// 两组负载：整数乘加链；乘加 + 比较 + 选择 + 异或的混合负载。两侧输出逐字节一致是前置条件。
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Text.Json;

namespace ImgCs.Benchmarks;

internal static class SimdWidthProbe
{
    private const int VectorCount = 65_536;
    private const int Rounds = 24;
    private const int TailRounds = 6;

    public static int Run()
    {
        var cpu = Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER") ?? "unknown";
        var build = BuildShape();
        if (!Vector512.IsHardwareAccelerated || !System.Runtime.Intrinsics.X86.Avx512F.IsSupported)
        {
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                probe = "simd-width",
                cpu,
                build,
                skipped = true,
                reason = "Vector512.IsHardwareAccelerated 或 Avx512F.IsSupported 为 false",
            }, new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }

        var random = new Random(0x512);
        var a = new int[VectorCount * 16];
        var b = new int[a.Length];
        var c = new int[a.Length];
        var d = new int[a.Length];
        for (var i = 0; i < a.Length; i++)
        {
            a[i] = random.Next(-4096, 4096);
            b[i] = random.Next(-4096, 4096);
            c[i] = random.Next(-4096, 4096);
            d[i] = random.Next(-4096, 4096);
        }

        var output256 = new int[a.Length];
        var output512 = new int[a.Length];
        MulAdd256(a, b, c, output256);
        MulAdd512(a, b, c, output512);
        var mulAddEqual = output256.AsSpan().SequenceEqual(output512);

        Mixed256(a, b, c, d, output256);
        Mixed512(a, b, c, d, output512);
        var mixedEqual = output256.AsSpan().SequenceEqual(output512);

        var mulAdd = MeasurePair(
            "muladd",
            () => MulAdd256(a, b, c, output256),
            () => MulAdd512(a, b, c, output512));
        var mixed = MeasurePair(
            "mixed",
            () => Mixed256(a, b, c, d, output256),
            () => Mixed512(a, b, c, d, output512));

        Console.WriteLine(JsonSerializer.Serialize(new
        {
            probe = "simd-width",
            cpu,
            build,
            skipped = false,
            vector512HardwareAccelerated = Vector512.IsHardwareAccelerated,
            avx512FSupported = System.Runtime.Intrinsics.X86.Avx512F.IsSupported,
            rounds = Rounds,
            tailRounds = TailRounds,
            vectorCount = VectorCount,
            correctness = new { mulAddEqual, mixedEqual },
            mulAdd,
            mixed,
        }, new JsonSerializerOptions { WriteIndented = true }));
        return mulAddEqual && mixedEqual ? 0 : 1;
    }

    private static PairResult MeasurePair(string name, Action a, Action b)
    {
        for (var i = 0; i < 3; i++)
        {
            a();
            b();
        }

        var aTimes = new double[Rounds];
        var bTimes = new double[Rounds];
        for (var round = 0; round < Rounds; round++)
        {
            var aFirst = round % 4 == 0 || round % 4 == 3;
            if (aFirst)
            {
                aTimes[round] = MeasureOne(a);
                bTimes[round] = MeasureOne(b);
            }
            else
            {
                bTimes[round] = MeasureOne(b);
                aTimes[round] = MeasureOne(a);
            }
        }

        var aTail = Tail(aTimes);
        var bTail = Tail(bTimes);
        var aMedian = Median(aTail);
        var bMedian = Median(bTail);
        var noise = Math.Max(0.02, Math.Max(HalfRange(aTail) / aMedian, HalfRange(bTail) / bMedian));
        return new PairResult(name, aMedian, bMedian, bMedian / aMedian, aMedian / bMedian, noise);
    }

    private static double MeasureOne(Action action)
    {
        var watch = Stopwatch.StartNew();
        action();
        watch.Stop();
        return watch.Elapsed.TotalMilliseconds;
    }

    private static void MulAdd256(int[] a, int[] b, int[] c, int[] output)
    {
        var va = MemoryMarshal.Cast<int, Vector256<int>>(a.AsSpan());
        var vb = MemoryMarshal.Cast<int, Vector256<int>>(b.AsSpan());
        var vc = MemoryMarshal.Cast<int, Vector256<int>>(c.AsSpan());
        var result = MemoryMarshal.Cast<int, Vector256<int>>(output.AsSpan());
        for (var i = 0; i < va.Length; i += 2)
        {
            result[i] = unchecked((va[i] * vb[i] + vc[i]) * 3);
            result[i + 1] = unchecked((va[i + 1] * vb[i + 1] + vc[i + 1]) * 3);
        }
    }

    private static void MulAdd512(int[] a, int[] b, int[] c, int[] output)
    {
        var va = MemoryMarshal.Cast<int, Vector512<int>>(a.AsSpan());
        var vb = MemoryMarshal.Cast<int, Vector512<int>>(b.AsSpan());
        var vc = MemoryMarshal.Cast<int, Vector512<int>>(c.AsSpan());
        var result = MemoryMarshal.Cast<int, Vector512<int>>(output.AsSpan());
        for (var i = 0; i < va.Length; i++)
        {
            result[i] = unchecked((va[i] * vb[i] + vc[i]) * 3);
        }
    }

    private static void Mixed256(int[] a, int[] b, int[] c, int[] d, int[] output)
    {
        var va = MemoryMarshal.Cast<int, Vector256<int>>(a.AsSpan());
        var vb = MemoryMarshal.Cast<int, Vector256<int>>(b.AsSpan());
        var vc = MemoryMarshal.Cast<int, Vector256<int>>(c.AsSpan());
        var vd = MemoryMarshal.Cast<int, Vector256<int>>(d.AsSpan());
        var result = MemoryMarshal.Cast<int, Vector256<int>>(output.AsSpan());
        var min = Vector256.Create(-2048);
        var max = Vector256.Create(2047);
        for (var i = 0; i < va.Length; i++)
        {
            var value = unchecked(va[i] * vb[i] + vc[i]);
            result[i] = Vector256.Min(Vector256.Max(value, min), max) ^ vd[i];
        }
    }

    private static void Mixed512(int[] a, int[] b, int[] c, int[] d, int[] output)
    {
        var va = MemoryMarshal.Cast<int, Vector512<int>>(a.AsSpan());
        var vb = MemoryMarshal.Cast<int, Vector512<int>>(b.AsSpan());
        var vc = MemoryMarshal.Cast<int, Vector512<int>>(c.AsSpan());
        var vd = MemoryMarshal.Cast<int, Vector512<int>>(d.AsSpan());
        var result = MemoryMarshal.Cast<int, Vector512<int>>(output.AsSpan());
        var min = Vector512.Create(-2048);
        var max = Vector512.Create(2047);
        for (var i = 0; i < va.Length; i++)
        {
            var value = unchecked(va[i] * vb[i] + vc[i]);
            result[i] = Vector512.Min(Vector512.Max(value, min), max) ^ vd[i];
        }
    }

    private static double[] Tail(double[] values)
    {
        var sorted = (double[])values.Clone();
        Array.Sort(sorted);
        return sorted[^TailRounds..];
    }

    private static double Median(double[] values)
    {
        var sorted = (double[])values.Clone();
        Array.Sort(sorted);
        var middle = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    }

    private static double HalfRange(double[] values) => (values[^1] - values[0]) / 2;

    private static string BuildShape()
    {
#if DEBUG
        return "Debug";
#else
        return "Release";
#endif
    }

    private sealed record PairResult(
        string Name,
        double Vector256MedianMs,
        double Vector512MedianMs,
        double Vector512OverVector256,
        double Vector256OverVector512,
        double NoiseBand);
}
