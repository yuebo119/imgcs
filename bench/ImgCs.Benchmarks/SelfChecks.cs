// 骨架自检五项（T-M0-05 至 T-M0-08 + 并行路径）。自检回答「测量装置本身可信吗」，不回答任何性能结论。
using System.Security.Cryptography;
using System.Text;
using ImgCs.TestKit;

namespace ImgCs.Benchmarks;

internal static class SelfChecks
{
    public static readonly string[] Names = ["sentinel", "timing", "corpus", "oracle", "parallel"];

    public static bool TryRun(string name, out string report, out bool passed)
    {
        passed = false;
        switch (name)
        {
            case "sentinel": (report, passed) = RunSentinel(); return true;
            case "timing": (report, passed) = RunTiming(); return true;
            case "corpus": (report, passed) = RunCorpus(); return true;
            case "oracle": (report, passed) = RunOracle(); return true;
            case "parallel": (report, passed) = ParallelEligibilityProbe.SelfCheck(); return true;
            default: report = $"未知的自检项：{name}（可选：{string.Join(", ", Names)}）"; return false;
        }
    }

    /// <summary>
    /// T-M0-05：注入 10% 漂移必须报红，不注入必须绿。容差 2%（ADR-004 决策 3）。
    /// 两条路径都验证：合成样本检验判定逻辑，真实计时检验测量链路。
    /// </summary>
    private static (string Report, bool Ok) RunSentinel()
    {
        var lines = new List<string>();
        var ok = true;

        var baseline = new[]
        {
            new PerfSample("jpeg-baseline@1920x1080", 100.0, "HASH-A"),
            new PerfSample("png-noninterlaced@1920x1080", 200.0, "HASH-B"),
        };

        var identical = Sentinel.Validate(baseline, baseline.ToArray());
        var greenAsExpected = identical.Count == 0;
        ok &= greenAsExpected;
        lines.Add($"合成样本/无漂移：{(greenAsExpected ? "绿" : "红")}（问题 {identical.Count} 条）");

        var slowed = baseline.Select(s => s with { MedianMs = s.MedianMs * 1.10 }).ToArray();
        var driftProblems = Sentinel.Validate(baseline, slowed);
        var redAsExpected = driftProblems.Count == baseline.Length;
        ok &= redAsExpected;
        lines.Add($"合成样本/注入 10%：{(redAsExpected ? "红（符合预期）" : "未报红，判定失效")}（问题 {driftProblems.Count} 条）");
        foreach (var problem in driftProblems) lines.Add("  " + problem);

        var changedHash = new[] { new PerfSample("jpeg-baseline@1920x1080", 100.0, "HASH-X") };
        var hashProblems = Sentinel.Validate([baseline[0]], changedHash);
        var hashRed = hashProblems.Any(p => p.Contains("产物变更", StringComparison.Ordinal));
        ok &= hashRed;
        lines.Add($"产物哈希变更：{(hashRed ? "红（符合预期）" : "未报红，判定失效")}");

        var missing = Sentinel.Validate(baseline, [baseline[0]]);
        var missingRed = missing.Any(p => p.Contains("缺失", StringComparison.Ordinal));
        ok &= missingRed;
        lines.Add($"哨兵项缺失：{(missingRed ? "红（符合预期）" : "未报红，判定失效")}");

        // 真实计时：同一用例放大 1.1 倍工作量，漂移必须越过 2% 容差。
        // 单次约 15 ms，先后顺序效应（后测更快）会盖过 10% 工作量差（单轮实测 -14% 到 +12%），
        // 故 A/B/B/A 交替 4 轮、两侧各取最小值（同批交替 + 多批取最小，ADR-004 与 R1）。
        double normalBest = double.MaxValue;
        double slowerBest = double.MaxValue;
        for (var round = 0; round < 4; round++)
        {
            normalBest = Math.Min(normalBest, CaseRunner.Measure(new WorkCase("selfcheck-sentinel", 1.0), warmup: 1, iterations: 3).MedianMs);
            slowerBest = Math.Min(slowerBest, CaseRunner.Measure(new WorkCase("selfcheck-sentinel", 1.1), warmup: 1, iterations: 3).MedianMs);
            slowerBest = Math.Min(slowerBest, CaseRunner.Measure(new WorkCase("selfcheck-sentinel", 1.1), warmup: 1, iterations: 3).MedianMs);
            normalBest = Math.Min(normalBest, CaseRunner.Measure(new WorkCase("selfcheck-sentinel", 1.0), warmup: 1, iterations: 3).MedianMs);
        }

        var realDrift = (slowerBest - normalBest) / normalBest;
        var realRed = realDrift > 0.02;
        ok &= realRed;
        lines.Add($"真实计时/放大 1.1 倍：漂移 {realDrift:P1}（阈值 2.0%）→ {(realRed ? "红（符合预期）" : "未报红")}");

        return (Join(ok, "sentinel", lines), ok);
    }

    /// <summary>
    /// T-M0-06：预热与迭代次数可观察、中位数与手算一致、内核测量不触发 GC 屏障。
    /// </summary>
    private static (string Report, bool Ok) RunTiming()
    {
        var lines = new List<string>();
        var ok = true;

        var oddMedian = CaseRunner.MedianOf([3.0, 1.0, 2.0]);
        var evenMedian = CaseRunner.MedianOf([4.0, 2.0, 1.0, 3.0]);
        var medianOk = Math.Abs(oddMedian - 2.0) < 1e-12 && Math.Abs(evenMedian - 2.5) < 1e-12;
        ok &= medianOk;
        lines.Add($"中位数：奇数样本 {oddMedian}（手算 2）、偶数样本 {evenMedian}（手算 2.5）→ {(medianOk ? "一致" : "不一致")}");

        var counted = new CountingCase();
        CaseRunner.Measure(counted, warmup: 2, iterations: 5);
        var endToEndOk = counted.RunCount == 7 &&
                         CaseRunner.LastWarmupCount == 2 &&
                         CaseRunner.LastIterationCount == 5;
        ok &= endToEndOk;
        lines.Add($"端到端计数：Run={counted.RunCount}（期望 7）、预热={CaseRunner.LastWarmupCount}（期望 2）、迭代={CaseRunner.LastIterationCount}（期望 5）");

        var barrierBefore = GcBarrier.RunCount;
        CaseRunner.MeasureKernel(new CountingKernelCase(), warmup: 3, iterations: 21);
        var barrierAfter = GcBarrier.RunCount;
        var kernelOk = barrierBefore == barrierAfter &&
                       CaseRunner.LastKernelWarmupCount == 3 &&
                       CaseRunner.LastKernelIterationCount == 21;
        ok &= kernelOk;
        lines.Add($"内核计数：预热={CaseRunner.LastKernelWarmupCount}（期望 3）、迭代={CaseRunner.LastKernelIterationCount}（期望 21）、GC 屏障增量={barrierAfter - barrierBefore}（期望 0）");

        return (Join(ok, "timing", lines), ok);
    }

    /// <summary>
    /// T-M0-07：同种子两次哈希相同，不同 profile 与不同种子哈希不同；输出语料登记表。
    /// </summary>
    private static (string Report, bool Ok) RunCorpus()
    {
        const ulong seed = 0xC0FFEE;
        const int width = 1920;
        const int height = 1080;

        var lines = new List<string>();
        var ok = true;
        lines.Add($"生成参数：SplitMix64（种子 0x{seed:X}），{width}×{height}，RGBA8");
        lines.Add("| profile | SHA-256 |");
        lines.Add("|---|---|");

        var seen = new Dictionary<string, TestCorpusProfile>(StringComparer.OrdinalIgnoreCase);
        foreach (var profile in Enum.GetValues<TestCorpusProfile>())
        {
            var first = TestCorpus.Sha256Hex(TestCorpus.Build(profile, width, height, seed));
            var second = TestCorpus.Sha256Hex(TestCorpus.Build(profile, width, height, seed));
            var otherSeed = TestCorpus.Sha256Hex(TestCorpus.Build(profile, width, height, seed + 1));

            var sameSeedOk = string.Equals(first, second, StringComparison.OrdinalIgnoreCase);
            var seedSensitiveOk = !string.Equals(first, otherSeed, StringComparison.OrdinalIgnoreCase);
            var uniqueOk = !seen.TryGetValue(first, out var other) || other == profile;
            seen[first] = profile;

            ok &= sameSeedOk && seedSensitiveOk && uniqueOk;
            lines.Add($"| {profile} | {first} |");
            lines.Add($"  同种子一致={(sameSeedOk ? "是" : "否")}，换种子变化={(seedSensitiveOk ? "是" : "否")}，跨 profile 唯一={(uniqueOk ? "是" : "否")}");
        }

        return (Join(ok, "corpus", lines), ok);
    }

    /// <summary>
    /// T-M0-08：首差定位、等长相同返回 -1、长度不等返回公共长度、SHA-256 匹配已知向量。
    /// </summary>
    private static (string Report, bool Ok) RunOracle()
    {
        var lines = new List<string>();
        var ok = true;

        var knownVector = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("abc")));
        const string expected = "BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD";
        var hashOk = string.Equals(knownVector, expected, StringComparison.OrdinalIgnoreCase);
        ok &= hashOk;
        lines.Add($"SHA-256(abc)：{knownVector} → {(hashOk ? "与已知向量一致" : "与已知向量不一致")}");

        var equalSame = OracleKit.FirstDifference([1, 2, 3], [1, 2, 3]);
        var equalOk = equalSame == -1;
        ok &= equalOk;
        lines.Add($"等长相同：首差={equalSame}（期望 -1）");

        var knownDiff = OracleKit.FirstDifference([1, 2, 3, 4], [1, 2, 9, 4]);
        var diffOk = knownDiff == 2;
        ok &= diffOk;
        lines.Add($"已知差异位置 2：首差={knownDiff}（期望 2）");

        var lengthDiff = OracleKit.FirstDifference([1, 2, 3, 4], [1, 2, 3]);
        var lengthOk = lengthDiff == 3;
        ok &= lengthOk;
        lines.Add($"长度不等（公共长度 3）：首差={lengthDiff}（期望 3）");

        return (Join(ok, "oracle", lines), ok);
    }

    private static string Join(bool ok, string name, List<string> lines)
    {
        var header = $"[selfcheck {name}] {(ok ? "通过" : "失败")}";
        return header + Environment.NewLine + string.Join(Environment.NewLine, lines);
    }
}

/// <summary>可调工作量的假用例：真实计时链路自检用，不进入任何性能结论。</summary>
internal sealed class WorkCase(string caseName, double workFactor) : IBenchCase
{
    private const int BaseIterations = 6_000_000;

    public string CaseName { get; } = caseName;

    public byte[] Run()
    {
        var iterations = (int)(BaseIterations * workFactor);
        var accumulator = 0L;
        for (var i = 0; i < iterations; i++)
        {
            accumulator += (long)i * 31 % 1000003;
        }

        return BitConverter.GetBytes(accumulator);
    }
}

internal sealed class CountingCase : IBenchCase
{
    public string CaseName => "selfcheck-counting";

    public int RunCount { get; private set; }

    public byte[] Run()
    {
        RunCount++;
        return [0];
    }
}

internal sealed class CountingKernelCase : IKernelCase
{
    public string KernelName => "selfcheck-kernel";

    public void Run()
    {
        Span<byte> buffer = stackalloc byte[16];
        buffer[0] = 1;
    }
}
