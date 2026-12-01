// 并行资格探针（D0-04）：只在基准工程中运行，不接入生产编解码路径。
//
// 目的：在 DG-01 未通过时先验证两件事：
// 1. 用可复现的代表性负载测量串行段与独立段占比，给出 Amdahl 上限；
// 2. 验证 1/2/4/8 度数下独立条带的实际扩展与产物确定性。
//
// 代表性负载不是任何格式的完整编解码器：串行段采用带依赖的校验和，独立段采用
// Core 的 RGBA→BGRA 行转换。输出只用于评估并行基础设施，不写入性能阈值表。
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using ImgCs.Core.Pixels;

namespace ImgCs.Benchmarks;

internal static class ParallelEligibilityProbe
{
    private const int Width = 1920;
    private const int Height = 1080;
    private const int Rounds = 24;
    private const int TailRounds = 6;

    private static long _sink;

    public static int Run(string? arg)
    {
        var source = BuildSource();
        var destination = new byte[source.Length];
        var profiles = new[]
        {
            new Profile("row-independent", 1),
            new Profile("mixed", 4),
            new Profile("entropy-heavy", 12),
        };

        var results = new List<ProfileResult>();
        foreach (var profile in profiles)
        {
            var serialMs = Measure(() => SerialChecksum(source, profile.SerialPasses));
            var independentMs = Measure(() => PixelOps.RgbaToBgra(source, Width * 4, destination, Width * 4, Width, Height));
            var serialTotal = serialMs + independentMs;
            var parallelShare = serialTotal <= 0 ? 0 : independentMs / serialTotal;
            var scaling = new List<ScalingResult>();
            foreach (var degree in new[] { 1, 2, 4, 8 })
            {
                var threads = 0;
                var elapsed = Measure(() => threads = ConvertBands(source, destination, Width, Height, degree));
                scaling.Add(new ScalingResult(degree, elapsed, threads));
            }

            results.Add(new ProfileResult(
                profile.Name,
                profile.SerialPasses,
                serialMs,
                independentMs,
                parallelShare,
                Amdahl(parallelShare, 8),
                scaling));
        }

        Console.WriteLine(JsonSerializer.Serialize(new
        {
            probe = "parallel-eligibility",
            scope = "benchmark-only-representative-load",
            width = Width,
            height = Height,
            rounds = Rounds,
            tailRounds = TailRounds,
            processorCount = Environment.ProcessorCount,
            profiles = results,
        }, new JsonSerializerOptions { WriteIndented = true }));
        return 0;
    }

    public static (string Report, bool Ok) SelfCheck()
    {
        var lines = new List<string>();
        var ok = true;
        const int width = 256;
        const int height = 256;
        var anyParallelObserved = false;
        var source = BuildSource(width, height);
        var expected = new byte[source.Length];
        PixelOps.RgbaToBgra(source, width * 4, expected, width * 4, width, height);

        foreach (var degree in new[] { 1, 2, 4, 8 })
        {
            var covered = 0;
            for (var band = 0; band < degree; band++)
            {
                var (start, end) = BandRange(height, degree, band);
                covered += end - start;
            }

            var partitionOk = covered == height;
            ok &= partitionOk;
            lines.Add($"度数 {degree} 分区覆盖 {covered}/{height} 行：{(partitionOk ? "一致" : "不一致")}");

            var actual = new byte[source.Length];
            var threads = ConvertBands(source, actual, width, height, degree);
            var equal = actual.AsSpan().SequenceEqual(expected);
            ok &= equal;
            lines.Add($"度数 {degree} 产物一致={equal}，观察到线程 {threads}");

            if (degree > 1 && Environment.ProcessorCount > 1)
            {
                var parallelObserved = threads > 1;
                anyParallelObserved |= parallelObserved;
                lines.Add($"度数 {degree} 多线程路径={(parallelObserved ? "已执行" : "未执行")}");
            }
        }

        if (Environment.ProcessorCount > 1)
        {
            ok &= anyParallelObserved;
            lines.Add($"至少一个度数观察到多线程={anyParallelObserved}");
        }

        var amdahlOk = Math.Abs(Amdahl(0.5, 8) - 1.7777777777777777) < 1e-12;
        ok &= amdahlOk;
        lines.Add($"Amdahl(0.5, 8)={Amdahl(0.5, 8):F6}，手算 1.777778：{(amdahlOk ? "一致" : "不一致")}");

        var header = $"[selfcheck parallel] {(ok ? "通过" : "失败")}";
        return (header + Environment.NewLine + string.Join(Environment.NewLine, lines), ok);
    }

    private static int ConvertBands(byte[] source, byte[] destination, int width, int height, int degree)
    {
        var threads = new ConcurrentDictionary<int, byte>();
        if (degree == 1)
        {
            threads[Environment.CurrentManagedThreadId] = 0;
            PixelOps.RgbaToBgra(source, width * 4, destination, width * 4, width, height);
            return threads.Count;
        }

        Parallel.For(0, degree, new ParallelOptions { MaxDegreeOfParallelism = degree }, band =>
        {
            threads[Environment.CurrentManagedThreadId] = 0;
            var (start, end) = BandRange(height, degree, band);
            var rows = end - start;
            var bytes = rows * width * 4;
            PixelOps.RgbaToBgra(
                source.AsSpan(start * width * 4, bytes),
                width * 4,
                destination.AsSpan(start * width * 4, bytes),
                width * 4,
                width,
                rows);
        });
        return threads.Count;
    }

    private static (int Start, int End) BandRange(int height, int degree, int band) =>
        ((int)((long)band * height / degree), (int)((long)(band + 1) * height / degree));

    private static double Amdahl(double parallelShare, int degree) =>
        1.0 / ((1.0 - parallelShare) + parallelShare / degree);

    private static long SerialChecksum(ReadOnlySpan<byte> source, int passes)
    {
        long accumulator = 1;
        for (var pass = 0; pass < passes; pass++)
        {
            for (var i = 0; i < source.Length; i++)
            {
                accumulator = unchecked(accumulator * 31 + source[i]);
            }
        }

        _sink = accumulator;
        return accumulator;
    }

    private static double Measure(Action action)
    {
        for (var i = 0; i < 3; i++) action();
        var samples = new double[Rounds];
        for (var round = 0; round < Rounds; round++)
        {
            var watch = Stopwatch.StartNew();
            action();
            watch.Stop();
            samples[round] = watch.Elapsed.TotalMilliseconds;
        }

        Array.Sort(samples);
        return samples[^TailRounds..].OrderBy(static value => value).ElementAt(TailRounds / 2);
    }

    private static byte[] BuildSource(int width = Width, int height = Height)
    {
        var source = new byte[width * height * 4];
        uint state = 0x9E3779B9;
        for (var i = 0; i < source.Length; i++)
        {
            state = unchecked(state * 1664525 + 1013904223);
            source[i] = (byte)(state >> 24);
        }

        return source;
    }

    private readonly record struct Profile(string Name, int SerialPasses);
    private sealed record ScalingResult(int Degree, double MedianMs, int ThreadsObserved);
    private sealed record ProfileResult(
        string Name,
        int SerialPasses,
        double SerialMs,
        double IndependentMs,
        double ParallelShare,
        double Amdahl8UpperBound,
        List<ScalingResult> Scaling);
}
