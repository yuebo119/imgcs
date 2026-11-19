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
    /// <summary>最近一次端到端测量实际执行的预热次数（T-M0-06 判据：次数可观察）。</summary>
    public static int LastWarmupCount { get; private set; }

    /// <summary>最近一次端到端测量实际采样的迭代次数。</summary>
    public static int LastIterationCount { get; private set; }

    /// <summary>最近一次内核测量的预热次数。</summary>
    public static int LastKernelWarmupCount { get; private set; }

    /// <summary>最近一次内核测量的迭代次数。</summary>
    public static int LastKernelIterationCount { get; private set; }

    public static (double MedianMs, byte[] Product) Measure(IBenchCase benchCase, int warmup = 2, int iterations = 5)
    {
        LastWarmupCount = 0;
        LastIterationCount = 0;
        for (var i = 0; i < warmup; i++)
        {
            benchCase.Run();
            LastWarmupCount++;
        }

        var samples = new double[iterations];
        byte[] product = [];
        for (var i = 0; i < iterations; i++)
        {
            GcBarrier.Run();
            var watch = System.Diagnostics.Stopwatch.StartNew();
            product = benchCase.Run();
            watch.Stop();
            samples[i] = watch.Elapsed.TotalMilliseconds;
            LastIterationCount++;
        }

        return (MedianOf(samples), product);
    }

    /// <summary>
    /// 内核级计时器：不跑 GC 屏障。内核耗时在微秒级，gen2 回收会主导测量，
    /// 因此改用更多迭代次数取中位数，结果只用于加速比准入，不作端到端结论。
    /// </summary>
    public static double MeasureKernel(IKernelCase kernelCase, int warmup = 3, int iterations = 21)
    {
        LastKernelWarmupCount = 0;
        LastKernelIterationCount = 0;
        for (var i = 0; i < warmup; i++)
        {
            kernelCase.Run();
            LastKernelWarmupCount++;
        }

        var samples = new double[iterations];
        for (var i = 0; i < iterations; i++)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            kernelCase.Run();
            watch.Stop();
            samples[i] = watch.Elapsed.TotalMilliseconds;
            LastKernelIterationCount++;
        }

        return MedianOf(samples);
    }

    /// <summary>
    /// 中位数：排序后取中间项；偶数个样本取中间两项的平均值。
    /// 抽成独立方法以便用构造数据手算核对（T-M0-06）。
    /// </summary>
    public static double MedianOf(double[] samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        if (samples.Length == 0) throw new ArgumentException("样本不能为空", nameof(samples));

        var sorted = (double[])samples.Clone();
        Array.Sort(sorted);
        var middle = sorted.Length / 2;
        return sorted.Length % 2 == 1
            ? sorted[middle]
            : (sorted[middle - 1] + sorted[middle]) / 2.0;
    }
}

/// <summary>每用例前强制 gen2 回收，消除前序用例的大对象残留。仅端到端用例使用。</summary>
public static class GcBarrier
{
    /// <summary>累计执行次数；T-M0-06 用它证明内核级测量不触发 GC 屏障。</summary>
    public static int RunCount { get; private set; }

    public static void Run()
    {
        RunCount++;
        // 不压实：压实会搬动大对象堆里的目标缓冲，首触页成本会污染端到端计时
        // （同一份 TIFF 流在不同语料上曾出现 1.96 ms 与 6.8 ms 两种结果，字节完全相同）。
        // 这条修订偏离 ADR-004 决策 4 的字面（原为 compacting: true），已在 ADR 记录理由。
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: false);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: false);
    }
}
