// 基准入口。首版用自制 harness：多实现对同一语料同轮采集，见 docs/decisions/ADR-004-measurement.md。
// 自检：--selfcheck <sentinel|timing|corpus|oracle|all>；用例：--case <基准键> [--impl <实现名>]；BDN 补充入口：--bdn
using BenchmarkDotNet.Running;

namespace ImgCs.Benchmarks;

public static class Program
{
    private const int ExitUsage = 2;
    private const int ExitSelfCheckFailed = 1;
    private const int ExitCaseNotRegistered = 3;

    public static int Main(string[] args)
    {
        if (args.Length == 0)
        {
            Usage();
            return ExitUsage;
        }

        if (string.Equals(args[0], "--selfcheck", StringComparison.Ordinal))
        {
            if (args.Length < 2)
            {
                Usage();
                return ExitUsage;
            }

            return RunSelfChecks(args[1]);
        }

        if (string.Equals(args[0], "--bdn", StringComparison.Ordinal))
        {
            // 补充入口：BenchmarkDotNet 程序集扫描，作为自制 harness 的交叉核对手段（ADR-004）。
            BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args[1..]);
            return 0;
        }

        if (string.Equals(args[0], "--kernel", StringComparison.Ordinal))
        {
            return RunKernel(args.Length > 1 ? args[1] : "idct");
        }

        var options = ParseArgs(args);
        if (options is null)
        {
            Usage();
            return ExitUsage;
        }

        Console.WriteLine($"case={options.Case} impl={options.Impl ?? "all"} warmup={options.Warmup} iterations={options.Iterations}");
        Console.WriteLine("状态：用例注册表在 M1 接入首个格式后填充；当前没有任何已注册用例。");
        return ExitCaseNotRegistered;
    }

    private static int RunSelfChecks(string name)
    {
        if (string.Equals(name, "all", StringComparison.Ordinal))
        {
            var failed = 0;
            foreach (var check in SelfChecks.Names)
            {
                if (!SelfChecks.TryRun(check, out var report, out var passed))
                {
                    Console.Error.WriteLine(report);
                    return ExitUsage;
                }

                Console.WriteLine(report);
                if (!passed) failed++;
            }

            Console.WriteLine(failed == 0 ? "自检四项全部通过" : $"自检失败 {failed} 项");
            return failed == 0 ? 0 : ExitSelfCheckFailed;
        }

        if (!SelfChecks.TryRun(name, out var single, out var ok))
        {
            Console.Error.WriteLine(single);
            return ExitUsage;
        }

        Console.WriteLine(single);
        return ok ? 0 : ExitSelfCheckFailed;
    }

    private static int RunKernel(string kernel)
    {
        if (!string.Equals(kernel, "idct", StringComparison.Ordinal))
        {
            Console.Error.WriteLine($"未知的内核沙盒：{kernel}（可选：idct）");
            return ExitUsage;
        }

        var scalar = CaseRunner.MeasureKernel(new IdctBatchScalarKernel(), warmup: 3, iterations: 21);
        var vector256 = CaseRunner.MeasureKernel(new IdctBatchVector256Kernel(), warmup: 3, iterations: 21);
        var vector128 = CaseRunner.MeasureKernel(new IdctBatchVector128Kernel(), warmup: 3, iterations: 21);
        var speedup = scalar / vector256;
        Console.WriteLine($"jpeg.idct.batch scalar={scalar:F4} ms vector128={vector128:F4} ms vector256={vector256:F4} ms speedup={speedup:F2}x");
        Console.WriteLine(speedup >= 1.3 ? "阶段 2 准入：达标（≥1.3×）" : "阶段 2 准入：未达标（<1.3×）");
        return speedup >= 1.3 ? 0 : 1;
    }

    private static void Usage()
    {
        Console.Error.WriteLine("用法：");
        Console.Error.WriteLine("  --selfcheck <sentinel|timing|corpus|oracle|all>");
        Console.Error.WriteLine("  --case <基准键> [--impl <实现名>] [--warmup N] [--iterations N]");
        Console.Error.WriteLine("  --bdn [BenchmarkDotNet 过滤参数]");
        Console.Error.WriteLine("  --kernel idct");
    }

    private static Options? ParseArgs(string[] args)
    {
        string? benchmarkCase = null;
        string? impl = null;
        var warmup = 2;
        var iterations = 5;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--case":
                    benchmarkCase = i + 1 < args.Length ? args[++i] : null;
                    break;
                case "--impl":
                    impl = i + 1 < args.Length ? args[++i] : null;
                    break;
                case "--warmup":
                    if (i + 1 < args.Length && int.TryParse(args[++i], out var w)) warmup = w;
                    break;
                case "--iterations":
                    if (i + 1 < args.Length && int.TryParse(args[++i], out var n)) iterations = n;
                    break;
                default:
                    return null;
            }
        }

        return benchmarkCase is null ? null : new Options(benchmarkCase, impl, warmup, iterations);
    }

    private sealed record Options(string Case, string? Impl, int Warmup, int Iterations);
}
