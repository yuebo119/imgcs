// 基准入口。首版用自制 harness：四实现对同一语料同轮采集，见 docs/decisions/ADR-004-measurement.md。
// 用例以解析参数方式调用：--case <基准键> --impl <实现名>
using System.Diagnostics;

namespace ImgCs.Benchmarks;

public static class Program
{
    public static int Main(string[] args)
    {
        var options = ParseArgs(args);
        if (options is null)
        {
            Console.Error.WriteLine("用法：--case <基准键> [--impl <实现名>] [--warmup N] [--iterations N]");
            return 2;
        }

        Console.WriteLine($"case={options.Case} impl={options.Impl ?? "all"}");
        Console.WriteLine("状态：骨架就位，用例在 M1 接入被测库与对照实现后填充。");
        return 0;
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
