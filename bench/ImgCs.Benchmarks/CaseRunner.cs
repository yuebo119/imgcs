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
    /// <summary>
    /// 快速档（--quick）：降低自适应门槛（预热 ≥15 ms、采样 ≥80 ms），供日常迭代探测省时。
    /// 判定批禁止使用；quick 批的数值不进 perf-thresholds 判定（与 AOT/JIT 两形态分离同理）。
    /// </summary>
    public static bool QuickMode { get; set; }

    /// <summary>最近一次端到端测量实际执行的预热次数（T-M0-06 判据：次数可观察）。</summary>
    public static int LastWarmupCount { get; private set; }

    /// <summary>最近一次端到端测量实际采样的迭代次数。</summary>
    public static int LastIterationCount { get; private set; }

    /// <summary>最近一次内核测量的预热次数。</summary>
    public static int LastKernelWarmupCount { get; private set; }

    /// <summary>最近一次内核测量的迭代次数。</summary>
    public static int LastKernelIterationCount { get; private set; }

    public static (double MedianMs, byte[] Product) Measure(IBenchCase benchCase, int warmup = 0, int iterations = 0)
    {
        LastWarmupCount = 0;
        LastIterationCount = 0;

        // 自适应预热与迭代（ADR-004 修订，2026-11-20）：小图单次可能只有 0.01 ms，
        // 固定 3+11 次会让被测方法停在 tier0，实测同一解码连续 1925 次 1.039 ms、
        // 3+21 次 7.275 ms（差 7 倍）。规则：探 3 次估单次耗时，预热累计 ≥50 ms、
        // 采样累计 ≥250 ms，两者都有次数上下限，显式传入的 warmup/iterations 优先。
        var probe = System.Diagnostics.Stopwatch.StartNew();
        var probeCount = warmup > 0 ? Math.Min(warmup, 3) : 3;
        for (var i = 0; i < probeCount; i++)
        {
            benchCase.Run();
            LastWarmupCount++;
        }

        probe.Stop();
        var perRun = Math.Max(probe.Elapsed.TotalMilliseconds / probeCount, 0.001);
        var warmupBudget = QuickMode ? 15.0 : 50.0;
        var sampleBudget = QuickMode ? 80.0 : 250.0;
        var warmupTarget = warmup > 0 ? warmup : (int)Math.Clamp(Math.Ceiling(warmupBudget / perRun), 3, QuickMode ? 30 : 60);
        // tier0 死锁防护（2026-11-30 第 124 轮实证）：单次 5–20 ms 的用例在 15/50 ms 预热预算内只能跑
        // 3–10 次，够不到 tier1 晋升阈值（约 30 次调用，见 external 观察批首图 9.8 ms vs tier1 0.96 ms，
        // 与小尺寸批整批放大 2–46×）；单次越慢预热次数越少，自我锁定。小用例强制预热 ≥35 次；
        // ≥20 ms 的大用例保持预算制（35 × 471 ms 的 PNG enc 成本不可接受，且其 tier0/tier1 差距小）。
        // 显式传入 warmup 时尊重调用方。
        if (warmup == 0 && perRun < 20.0) warmupTarget = Math.Max(warmupTarget, 35);
        // 采样下限按单次耗时分级（2026-11-21）：≥100 ms 的键单次已含大量工作，JIT 预热后迭代方差小，
        // 固定 11 次下限意味着每段 1.1 s+ 强制成本（PNG enc 471 ms × 11 = 5.2 s/段）；分级后经
        // 哨兵 A/B/B/A 自检与判定批对照验证比值漂移方可入判定（perf-thresholds 头部「测量有效性」注记）。
        var minIterations = QuickMode ? 7 : perRun >= 100 ? 5 : perRun >= 50 ? 8 : 11;
        var iterationTarget = iterations > 0 ? iterations : (int)Math.Clamp(Math.Ceiling(sampleBudget / perRun), minIterations, QuickMode ? 60 : 200);

        // 墙钟下限（2026-11-30 第二轮）：tier1 由后台编译线程异步替换，冷进程内整个解码调用链的
        // 方法同时排队编译，50 ms 不够（64×64 PNG 预热 83 次/50 ms 仍 tier0 0.62 ms，
        // DOTNET_TieredCompilation=0 同批 0.03 ms）；小用例额外要求预热 ≥200 ms，上限 3000 次。
        var warmupFloorMs = warmup == 0 && perRun < 20.0 ? 200.0 : 0.0;
        var warmupWatch = System.Diagnostics.Stopwatch.StartNew();
        for (var i = LastWarmupCount; i < warmupTarget
            || (warmupFloorMs > 0 && warmupWatch.Elapsed.TotalMilliseconds < warmupFloorMs && i < 3000); i++)
        {
            benchCase.Run();
            LastWarmupCount++;
        }

        var samples = new double[iterationTarget];
        byte[] product = [];
        for (var i = 0; i < iterationTarget; i++)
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
    public static double MeasureKernel(IKernelCase kernelCase, int warmup = 0, int iterations = 0)
    {
        LastKernelWarmupCount = 0;
        LastKernelIterationCount = 0;

        // 与端到端同一套自适应规则（无 GC 屏障，目标时间减半）
        var probe = System.Diagnostics.Stopwatch.StartNew();
        var probeCount = warmup > 0 ? Math.Min(warmup, 3) : 3;
        for (var i = 0; i < probeCount; i++)
        {
            kernelCase.Run();
            LastKernelWarmupCount++;
        }

        probe.Stop();
        var perRun = Math.Max(probe.Elapsed.TotalMilliseconds / probeCount, 0.0001);
        var warmupTarget = warmup > 0 ? warmup : (int)Math.Clamp(Math.Ceiling(25.0 / perRun), 3, 60);
        var iterationTarget = iterations > 0 ? iterations : (int)Math.Clamp(Math.Ceiling(125.0 / perRun), 21, 400);

        for (var i = LastKernelWarmupCount; i < warmupTarget; i++)
        {
            kernelCase.Run();
            LastKernelWarmupCount++;
        }

        var samples = new double[iterationTarget];
        for (var i = 0; i < iterationTarget; i++)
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
    /// 双侧交替测量（2026-11-29 口径升级）：ours/ref 共享一次预热与同一 GC 屏障，
    /// 采样按迭代级 ABBA 反平衡交替（4 轮循环 A-B/B-A/B-A/A-B），各自收样本取中位。
    /// 语义与顺序口径一致（同预热与采样预算、同屏障、同中位数、双侧同批同语料），
    /// 只把交替粒度从「语料级」细到「迭代级」，消掉「一侧整段跑完再跑另一侧」时
    /// 机器状态漂移（频率 boost 衰减、缓存冷热）对 ratio 的系统性偏置，历史批比值
    /// 与新口径可直接对照。两侧单次耗时差异大时按各自 perRun 定迭代目标，采满一侧
    /// 该轮只跑另一侧；产物返回 ours 侧（调用方只需 ours 产物字节）。
    /// </summary>
    public static (double OurMedianMs, double RefMedianMs, byte[] Product, byte[] RefProduct) MeasurePaired(IBenchCase ourCase, IBenchCase refCase)
    {
        // 预热：两侧各自独立预算（≥50 ms 累计 / quick 15 ms），次数上限同 Measure
        Warmup(ourCase, QuickMode ? 15.0 : 50.0, QuickMode ? 30 : 60);
        Warmup(refCase, QuickMode ? 15.0 : 50.0, QuickMode ? 30 : 60);

        var ourTarget = SampleTarget(ourCase);
        var refTarget = SampleTarget(refCase);
        var rounds = Math.Max(ourTarget, refTarget);

        var ourSamples = new double[ourTarget];
        var refSamples = new double[refTarget];
        byte[] product = [];
        byte[] refProduct = [];
        var ourIndex = 0;
        var refIndex = 0;
        for (var round = 0; round < rounds; round++)
        {
            GcBarrier.Run();
            // ABBA：round 0 与 3 的倍数 ours 先，round 1、2 ref 先
            var oursFirst = round % 4 == 0 || round % 4 == 3;
            for (var side = 0; side < 2; side++)
            {
                var runOurs = side == 0 ? oursFirst : !oursFirst;
                if (runOurs)
                {
                    if (ourIndex >= ourTarget) continue;
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    product = ourCase.Run();
                    watch.Stop();
                    ourSamples[ourIndex++] = watch.Elapsed.TotalMilliseconds;
                }
                else
                {
                    if (refIndex >= refTarget) continue;
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    refProduct = refCase.Run();
                    watch.Stop();
                    refSamples[refIndex++] = watch.Elapsed.TotalMilliseconds;
                }
            }
        }

        LastIterationCount = ourTarget + refTarget;
        return (MedianOf(ourSamples), MedianOf(refSamples), product, refProduct);
    }

    /// <summary>预热到累计预算（次数上限内）；LastWarmupCount 记 ours+ref 合计（诊断用）。</summary>
    private static void Warmup(IBenchCase benchCase, double budgetMs, int maxCount)
    {
        var count = 0;
        var probe = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 3; i++)
        {
            benchCase.Run();
            count++;
        }

        probe.Stop();
        var perRun = Math.Max(probe.Elapsed.TotalMilliseconds / 3, 0.001);
        var target = (int)Math.Clamp(Math.Ceiling(budgetMs / perRun), 3, maxCount);
        // tier0 死锁防护（与 Measure 同口径，2026-11-30 第 124 轮）：小用例 ≥35 次且墙钟 ≥50 ms。
        // external 观察批首图曾因此把 tier0 的 9 ms 报成最差项（真实 tier1 0.7–1.0 ms）。
        if (perRun < 20.0) target = Math.Max(target, 35);
        var floorMs = perRun < 20.0 ? 200.0 : 0.0;
        var floorWatch = System.Diagnostics.Stopwatch.StartNew();
        while (count < target || (floorMs > 0 && floorWatch.Elapsed.TotalMilliseconds < floorMs && count < 3000))
        {
            benchCase.Run();
            count++;
        }

        LastWarmupCount += count;
    }

    /// <summary>按单次耗时定采样目标（与 Measure 同规则：≥250 ms 累计 / quick 80 ms，分级下限）。</summary>
    private static int SampleTarget(IBenchCase benchCase)
    {
        var probe = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 3; i++) benchCase.Run();
        probe.Stop();
        var perRun = Math.Max(probe.Elapsed.TotalMilliseconds / 3, 0.001);
        var budget = QuickMode ? 80.0 : 250.0;
        var minIterations = QuickMode ? 7 : perRun >= 100 ? 5 : perRun >= 50 ? 8 : 11;
        return (int)Math.Clamp(Math.Ceiling(budget / perRun), minIterations, QuickMode ? 60 : 200);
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
