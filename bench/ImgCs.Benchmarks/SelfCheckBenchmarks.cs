// 自检基准类：哨兵工作量。它同时是 EPSL 对账脚本「基准类数」与「类是否接入入口」的机械承载
// （入口见 Program.cs 的 --bdn 分支）。结论不进入任何阈值判定。
using BenchmarkDotNet.Attributes;

namespace ImgCs.Benchmarks;

[MemoryDiagnoser]
public class SelfCheckBenchmarks
{
    private readonly WorkCase _work = new("selfcheck-benchmarks", 1.0);

    /// <summary>固定工作量：用于确认基准工具链本身可运行，不产生性能结论。</summary>
    [Benchmark]
    public byte[] SentinelWorkload() => _work.Run();
}
