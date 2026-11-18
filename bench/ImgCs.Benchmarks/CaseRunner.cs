// 基准用例契约。首版用自制 harness，不依赖 BenchmarkDotNet。
// 两套形态：端到端用例（IBenchCase）与内核级用例（IKernelCase），采集方式不同，见 ADR-004 决策 6。
namespace ImgCs.Benchmarks;

/// <summary>端到端用例：执行一次完整编解码并返回产物。M1 起由具体实现类落地。</summary>
public interface IBenchCase
{
    /// <summary>基准键，与 perf-thresholds.md 的行名一致。</summary>
    string CaseName { get; }

    /// <summary>执行一次并返回产物字节；产物用于哈希比对。</summary>
    byte[] Run();
}

/// <summary>内核级用例：输入已就位，只测单个内核。用于阶段 2 的加速比准入判定。</summary>
public interface IKernelCase
{
    /// <summary>内核标识，如 jpeg.idct / png.unfilter / jpeg.huffman-decode。</summary>
    string KernelName { get; }

    /// <summary>单次内核调用。输入缓冲由实现类在构造时准备。</summary>
    void Run();
}

/// <summary>端到端计时器：中位数 × N，预热若干次。每用例前强制 gen2 回收。</summary>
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

    /// <summary>
    /// 内核级计时器：不跑 GC 屏障。内核耗时在微秒级，gen2 回收会主导测量，
    /// 因此改用更多迭代次数取中位数，结果只用于加速比准入，不作端到端结论。
    /// </summary>
    public static double MeasureKernel(IKernelCase kernelCase, int warmup = 3, int iterations = 21)
    {
        for (var i = 0; i < warmup; i++) kernelCase.Run();

        var samples = new double[iterations];
        for (var i = 0; i < iterations; i++)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            kernelCase.Run();
            watch.Stop();
            samples[i] = watch.Elapsed.TotalMilliseconds;
        }

        Array.Sort(samples);
        return samples[samples.Length / 2];
    }
}

/// <summary>每用例前强制 gen2 回收，消除前序用例的大对象残留。仅端到端用例使用。</summary>
public static class GcBarrier
{
    public static void Run()
    {
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
    }
}
