// 基准用例契约。首版用自制 harness，不依赖 BenchmarkDotNet。
namespace ImgCs.Benchmarks;

/// <summary>所有基准用例实现此接口。M1 起由具体实现类落地。</summary>
public interface IBenchCase
{
    /// <summary>基准键，与 perf-thresholds.md 的行名一致。</summary>
    string CaseName { get; }

    /// <summary>执行一次并返回产物字节；产物用于哈希比对。</summary>
    byte[] Run();
}

/// <summary>计时器：中位数 × N，预热若干次。每用例前强制 gen2 回收。</summary>
public static class CaseRunner
{
    public static (double MedianMs, byte[] Product) Measure(IBenchCase benchCase, int warmup = 2, int iterations = 5)
    {
        for (var i = 0; i < warmup; i++) benchCase.Run();

        var samples = new double[iterations];
        byte[] product = [];
        for (var i = 0; i < iterations; i++)
        {
            GcBarrier.Run();
            var watch = System.Diagnostics.Stopwatch.StartNew();
            product = benchCase.Run();
            watch.Stop();
            samples[i] = watch.Elapsed.TotalMilliseconds;
        }

        Array.Sort(samples);
        return (samples[samples.Length / 2], product);
    }
}

/// <summary>每用例前强制 gen2 回收，消除前序用例的大对象残留。</summary>
public static class GcBarrier
{
    public static void Run()
    {
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
    }
}
