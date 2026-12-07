// 优化验证一条命令（ADR-009 决策 5）。
//
// 现状是「改一处内核后要手动跑段级探针、再跑端到端批、再手工比对阈值表」，每步都有已知陷阱：
// 段级探针的 9 轮窗口会落在 tier0（段值高估 1.6×，两次独立踩中）、端到端跨批漂移可达 2.6×、
// 死路索引与代码无链接。本脚本把这条路径收成一条命令与一份固定口径。
//
// 口径（ADR-004 修订与 perf-test-system v2 的既定形态）：
//   · 基线侧用 git worktree 检出，与当前工作树各自独立构建；
//   · 24 轮交替执行（偶数轮基线先跑、奇数轮当前先跑，抵消顺序带来的机器漂移），取末 6 轮中位；
//   · 噪声带 = 两侧末 6 轮的相对半极差与 2% 噪声门取大者；比值落在带内直接判「不可判定」，不报方向。
//
// 一处与 ADR 原文的实现偏差：ADR 写的是「同进程交替」。两个构建是两份同名程序集，
// 同一进程无法并存加载；此处退一步用「同一批次内进程级交替」（perf-test-system v2 的既定做法），
// 跨批漂移由交替顺序与末 6 轮中位控制。需要真正的同进程对照时，用 bench 里已有的
// `--kernel *-ab` 沙盒（同一构建内两种实现交替），它测的是形态选择而不是版本对照。
//
// 用法：
//   dotnet tools/scripts/ab-verify.cs --kernel crc32 [--baseline HEAD~1]
//   dotnet tools/scripts/ab-verify.cs --kernel jpeg-fdct --baseline main~3 --rounds 24 --tail 6
//   dotnet tools/scripts/ab-verify.cs --kernel crc32 --e2e JPEG --e2e-key jpeg-baseline
//   dotnet tools/scripts/ab-verify.cs --calibrate
//   dotnet tools/scripts/ab-verify.cs ... --json
//
// 退出码：0 有方向且方向可信 / 1 不可判定或参数错误 / 2 用法错误 / 3 校准失败。
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

internal static class AbVerify
{
    private const string WorktreeRoot = ".ab-verify";
    private const string DefaultMetric = @"(-?\d+\.\d+)\s*ms";
    private const double NoiseFloor = 0.02; // perf-thresholds / performance-plan 的 2% 噪声门

    private static readonly bool IsWindows = OperatingSystem.IsWindows();
    private static readonly string Exe = IsWindows ? "ImgCs.Benchmarks.exe" : "ImgCs.Benchmarks.dll";

    private sealed record Options(
        string? Kernel,
        string KernelArgs,
        string Baseline,
        int Rounds,
        int Tail,
        string MetricRegex,
        string? MetricLine,
        int MetricIndex,
        string? E2e,
        string? E2eKey,
        int E2eRounds,
        bool E2eFull,
        bool Json,
        bool Calibrate);

    private sealed record Side(string Dir, string Commit, string Label);

    public static int Run(string[] args)
    {
        Options options;
        try
        {
            options = ParseArgs(args);
        }
        catch (ArgumentException error)
        {
            Console.Error.WriteLine($"ab-verify: {error.Message}");
            Usage();
            return Tool.Usage;
        }

        var started = Environment.TickCount64;

        if (options.Calibrate)
        {
            // 校准用例：86d7942「CRC32 去掉每轮 Slice 边界检查，1.43×」是已确认的正收益改动。
            // 断言工具能测出当前（改动后）明显快于基线（改动前），否则固定口径本身不可信。
            const string anchor = "86d7942";
            options = options with
            {
                Kernel = "crc32",
                MetricLine = options.MetricLine ?? "8299611 B",
                MetricIndex = 0,
            };
            var baselineSide = EnsureWorktree($"{anchor}^") with { Label = $"{anchor}^（CRC 改动前）" };
            var currentSide = EnsureWorktree(anchor) with { Label = $"{anchor}（CRC 改动后）" };
            var result = Measure(options, baselineSide, currentSide);
            PrintReport(result, null);

            // 判据只要求「测出方向且超出噪声带」：幅度本身不作门槛——同一改动的绝对值跨批漂移可达 2.6×，
            // 拿台账上的 1.43× 去卡本机会把机器差异读成工具失效。
            var passed = result.Decidable && result.Ratio <= 0.95;
            Console.WriteLine(passed
                ? $"ab-verify 校准通过：测得 CRC 段降幅 {Tool.Fixed((1 - result.Ratio) * 100, 0)}%（1/{Tool.Fixed(result.Ratio, 2)}，方向与预期一致）"
                : $"ab-verify 校准失败：比值 {Tool.Fixed(result.Ratio, 3)}，预期明显小于 1（已知正收益改动）");
            if (options.Json)
            {
                var node = new JsonObject
                {
                    ["mode"] = "calibrate",
                    ["passed"] = passed,
                    ["result"] = ToJson(result),
                };
                Console.WriteLine(node.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true, IndentSize = 2, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }).Replace("\r\n", "\n"));
            }

            return passed ? Tool.Ok : 3;
        }

        var baseline = EnsureWorktree(options.Baseline) with { Label = options.Baseline };
        var current = new Side(Tool.RepoRoot, ResolveCommit("HEAD"), "HEAD（工作树）");
        var kernelResult = Measure(options, baseline, current);
        var e2eRows = options.E2e is not null ? MeasureEndToEnd(options, baseline, current) : null;
        PrintReport(kernelResult, e2eRows);

        Console.WriteLine($"ab-verify: 用时 {Tool.Fixed((Environment.TickCount64 - started) / 1000.0, 1)}s");
        if (options.Json)
        {
            var node = new JsonObject
            {
                ["mode"] = "kernel",
                ["result"] = ToJson(kernelResult),
                ["e2e"] = e2eRows is null ? null : E2eToJson(e2eRows),
            };
            Console.WriteLine(node.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true, IndentSize = 2, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }).Replace("\r\n", "\n"));
        }

        // 只有「可判定 + 有方向」才返回 0：不可判定在 CI 里不能当通过。
        return kernelResult.Decidable ? Tool.Ok : Tool.Fail;
    }

    private static void Usage() =>
        Console.Error.WriteLine(@"用法：
  dotnet tools/scripts/ab-verify.cs --kernel <名称> [--kernel-args ""<参数>""] [--baseline <ref>]
                          [--rounds 24] [--tail 6] [--metric-regex <正则>] [--metric-line <行内子串>] [--metric-index <n>（0 = 第一处，-1 = 最后一处）]
                          [--e2e <格式>] [--e2e-key <键名子串>] [--e2e-rounds 3] [--e2e-full] [--json]
  dotnet tools/scripts/ab-verify.cs --calibrate [--rounds 24] [--tail 6] [--json]

口径：24 轮进程级交替、取末 6 轮中位；比值落在噪声带内判「不可判定」。
--calibrate 用已确认的 1.43× 改动（CRC32 去边界检查）验证工具能测出方向。");

    private static Options ParseArgs(string[] argv)
    {
        var options = new Options(null, "", "HEAD~1", 24, 6, DefaultMetric, null, 0, null, null, 3, false, false, false);
        for (var i = 0; i < argv.Length; i++)
        {
            string Next()
            {
                if (i + 1 >= argv.Length)
                {
                    throw new ArgumentException($"{argv[i]} 缺少参数");
                }

                return argv[++i];
            }

            switch (argv[i])
            {
                case "--kernel":
                    options = options with { Kernel = Next() };
                    break;
                case "--kernel-args":
                    options = options with { KernelArgs = Next() };
                    break;
                case "--baseline":
                    options = options with { Baseline = Next() };
                    break;
                case "--rounds":
                    options = options with { Rounds = int.Parse(Next(), CultureInfo.InvariantCulture) };
                    break;
                case "--tail":
                    options = options with { Tail = int.Parse(Next(), CultureInfo.InvariantCulture) };
                    break;
                case "--metric-regex":
                    options = options with { MetricRegex = Next() };
                    break;
                case "--metric-line":
                    options = options with { MetricLine = Next() };
                    break;
                case "--metric-index":
                    options = options with { MetricIndex = int.Parse(Next(), CultureInfo.InvariantCulture) };
                    break;
                case "--e2e":
                    options = options with { E2e = Next() };
                    break;
                case "--e2e-key":
                    options = options with { E2eKey = Next() };
                    break;
                case "--e2e-rounds":
                    options = options with { E2eRounds = int.Parse(Next(), CultureInfo.InvariantCulture) };
                    break;
                case "--e2e-full":
                    // 端到端一栏默认走 --quick（省时、只报方向）；需要判定档口径时加这个开关。
                    options = options with { E2eFull = true };
                    break;
                case "--json":
                    options = options with { Json = true };
                    break;
                case "--calibrate":
                    options = options with { Calibrate = true };
                    break;
                default:
                    throw new ArgumentException($"未知参数 {argv[i]}");
            }
        }

        if (!options.Calibrate && options.Kernel is null)
        {
            throw new ArgumentException("缺少 --kernel（或使用 --calibrate）");
        }

        if (options.Tail < 2 || options.Tail > options.Rounds)
        {
            throw new ArgumentException("--tail 必须 ≥ 2 且 ≤ --rounds");
        }

        if (options.E2eRounds < 1)
        {
            throw new ArgumentException("--e2e-rounds 必须 ≥ 1");
        }

        return options;
    }

    private static string Git(params string[] args)
    {
        var (code, output, error) = Tool.Run("git", args, Tool.RepoRoot);
        if (code != 0)
        {
            throw new InvalidOperationException($"git {string.Join(" ", args)} 失败：{error.Trim()}");
        }

        return output.Trim();
    }

    private static string ResolveCommit(string reference) => Git("rev-parse", "--verify", $"{reference}^{{commit}}");

    /** 保证某个提交的只读工作树存在，返回路径。 */
    private static Side EnsureWorktree(string reference)
    {
        var commit = ResolveCommit(reference);
        var dir = Path.Combine(Tool.RepoRoot, WorktreeRoot, $"side-{commit[..8]}");
        if (!File.Exists(Path.Combine(dir, "ImgCs.slnx")))
        {
            Directory.CreateDirectory(Path.Combine(Tool.RepoRoot, WorktreeRoot));
            Git("worktree", "add", "--detach", dir, commit);
        }

        return new Side(dir, commit, reference);
    }

    private static void Build(string tree)
    {
        var project = Path.Combine(tree, "bench", "ImgCs.Benchmarks", "ImgCs.Benchmarks.csproj");
        var (code, stdout, stderr) = Tool.Run("dotnet", ["build", "-c", "Release", project, "--nologo", "-v", "quiet"], tree, 15 * 60 * 1000);
        if (code != 0)
        {
            Console.Error.WriteLine($"ab-verify: 构建失败（{Relative(tree)}）");
            Console.Error.WriteLine(stdout + stderr);
            Environment.Exit(3);
        }
    }

    private static string Relative(string tree)
    {
        var relative = Path.GetRelativePath(Tool.RepoRoot, tree).Replace('\\', '/');
        return relative.Length > 0 && relative != "." ? relative : ".";
    }

    private static string ProbePath(string tree) =>
        Path.Combine(tree, "bench", "ImgCs.Benchmarks", "bin", "Release", "net11.0", Exe);

    /** 跑一次探针，返回 stdout+stderr 全文。 */
    private static string RunProbe(string tree, List<string> probeArgs)
    {
        var executable = ProbePath(tree);
        var (command, args) = IsWindows
            ? (executable, probeArgs)
            : ("dotnet", new List<string> { executable }.Concat(probeArgs).ToList());
        var (code, stdout, stderr) = Tool.Run(command, args, tree, 10 * 60 * 1000);
        var text = stdout + stderr;
        if (code != 0)
        {
            Console.Error.WriteLine($"ab-verify: 探针返回 {code}（{Relative(tree)}）");
            Console.Error.WriteLine(text.Length > 4000 ? text[^4000..] : text);
            Environment.Exit(3);
        }

        return text;
    }

    private static double ExtractMetric(string text, string regex, int index, string? lineFilter)
    {
        // --metric-line：先按行过滤再匹配。多个度量同屏的探针（如 crc32 打印三档尺寸 × 两种实现）
        // 用它锁定唯一目标行，比数「第几处匹配」稳。
        var source = lineFilter is not null
            ? string.Join("\n", text.Split('\n').Where(line => line.Contains(lineFilter, StringComparison.Ordinal)))
            : text;
        var matches = Regex.Matches(source, regex, RegexOptions.Multiline);
        if (matches.Count == 0)
        {
            Console.Error.WriteLine($"ab-verify: 探针输出里匹配不到度量值（正则 {regex}{(lineFilter is not null ? $"，行过滤 \"{lineFilter}\"" : "")}）");
            Console.Error.WriteLine(text.Length > 2000 ? text[^2000..] : text);
            Environment.Exit(3);
        }

        var chosen = index < 0 ? matches[^1] : index < matches.Count ? matches[index] : null;
        if (chosen is null)
        {
            Console.Error.WriteLine($"ab-verify: --metric-index {index} 越界（共 {matches.Count} 个匹配）");
            Environment.Exit(3);
        }

        return double.Parse(chosen!.Groups[1].Value, CultureInfo.InvariantCulture);
    }

    private static double Median(List<double> values)
    {
        var sorted = values.OrderBy(value => value).ToList();
        var middle = sorted.Count / 2;
        return sorted.Count % 2 == 0 ? (sorted[middle - 1] + sorted[middle]) / 2 : sorted[middle];
    }

    /** 末 N 轮的相对半极差：噪声带的实测来源。 */
    private static double RelativeHalfRange(List<double> values)
    {
        var center = Median(values);
        if (center == 0)
        {
            return 0;
        }

        return (values.Max() - values.Min()) / 2 / center;
    }

    private static (bool Decidable, string Label) Verdict(double ratio, double band)
    {
        if (Math.Abs(ratio - 1) <= band)
        {
            return (false, "不可判定（比值落在噪声带内）");
        }

        return ratio < 1
            ? (true, $"当前更快 {Tool.Fixed(1 / ratio, 2)}×")
            : (true, $"当前更慢 {Tool.Fixed(ratio, 2)}×");
    }

    private sealed record KernelResult(
        string Kernel,
        string BaselineCommit,
        double BaselineMedianMs,
        List<double> BaselineTail,
        string CurrentCommit,
        double CurrentMedianMs,
        List<double> CurrentTail,
        double Ratio,
        double Band,
        bool Decidable,
        string Label);

    /**
     * 核心：两侧各自构建后进程级交替跑 rounds 轮，取末 tail 轮中位。
     */
    private static KernelResult Measure(Options options, Side baselineSide, Side currentSide)
    {
        Console.WriteLine($"ab-verify: 基线 {baselineSide.Label}（{baselineSide.Commit[..8]}） ↔ 当前 {currentSide.Label}");
        Console.WriteLine("ab-verify: 构建两侧…");
        Build(baselineSide.Dir);
        Build(currentSide.Dir);

        var probeArgs = new List<string> { "--kernel", options.Kernel! };
        probeArgs.AddRange(options.KernelArgs.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        var baselineSamples = new List<double>();
        var currentSamples = new List<double>();
        for (var round = 0; round < options.Rounds; round++)
        {
            var baselineFirst = round % 2 == 0;
            double Run(string tree) => ExtractMetric(RunProbe(tree, probeArgs), options.MetricRegex, options.MetricIndex, options.MetricLine);
            if (baselineFirst)
            {
                baselineSamples.Add(Run(baselineSide.Dir));
                currentSamples.Add(Run(currentSide.Dir));
            }
            else
            {
                currentSamples.Add(Run(currentSide.Dir));
                baselineSamples.Add(Run(baselineSide.Dir));
            }

            Console.Write($"\r ab-verify: {round + 1}/{options.Rounds} 轮");
        }

        Console.Write('\n');
        var tailBaseline = baselineSamples.Skip(baselineSamples.Count - options.Tail).ToList();
        var tailCurrent = currentSamples.Skip(currentSamples.Count - options.Tail).ToList();
        var baselineMedian = Median(tailBaseline);
        var currentMedian = Median(tailCurrent);
        var ratio = currentMedian / baselineMedian;
        var band = Math.Max(Math.Max(RelativeHalfRange(tailBaseline), RelativeHalfRange(tailCurrent)), NoiseFloor);
        var (decidable, label) = Verdict(ratio, band);

        return new KernelResult(
            options.Kernel!,
            baselineSide.Commit,
            baselineMedian,
            tailBaseline,
            currentSide.Commit,
            currentMedian,
            tailCurrent,
            ratio,
            band,
            decidable,
            label);
    }

    private sealed record E2eRow(
        string Key,
        double BaselineMs,
        double CurrentMs,
        double Ratio,
        double Band,
        bool Decidable,
        string Label,
        string SampleNote);

    /**
     * 端到端一栏：两侧交替跑 `--matrix <w> <h> --format X --quick [键名过滤]`，解析 ours= 列。
     * 端到端单轮成本远高于段级，默认只跑 3 轮，噪声带按实测半极差与 2% 取大者。
     */
    private static List<E2eRow> MeasureEndToEnd(Options options, Side baselineSide, Side currentSide)
    {
        var keyFilter = options.E2eKey;
        var matrixArgs = new List<string> { "--matrix", "1920", "1080", "--format", options.E2e! };
        if (!options.E2eFull)
        {
            matrixArgs.Add("--quick");
        }

        if (keyFilter is not null)
        {
            matrixArgs.Add(keyFilter);
        }

        // 矩阵判定行形态：`BMP@1920x1080 dec | ours 2.28 ms | ref 1.96 ms | ratio 1.162`
        var linePattern = new Regex(@"^(\S+)\s+(dec|enc)\s+\|\s+ours\s+([0-9.]+)\s+ms\s+\|\s+ref\s+([0-9.]+)\s+ms\s+\|\s+ratio\s+([0-9.]+)");
        Dictionary<string, double> Collect(string text)
        {
            var collected = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var line in text.Split('\n'))
            {
                var match = linePattern.Match(line.TrimEnd('\r'));
                if (!match.Success)
                {
                    continue;
                }

                collected[$"{match.Groups[1].Value} {match.Groups[2].Value}"] = double.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
            }

            return collected;
        }

        // --matrix 会把结果写进 <tree>/bench/results/。端到端一栏只是方向探测，产物不是入库数据，
        // 每次跑完按输出里的 written 行删掉，避免污染工作树。
        string RunMatrix(string tree)
        {
            var text = RunProbe(tree, matrixArgs);
            var written = Regex.Match(text, @"written\s+(\S+\.json)");
            if (written.Success)
            {
                var relativePath = written.Groups[1].Value.Replace('\\', '/');
                var path = Path.Combine(tree, relativePath);
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }

            return text;
        }

        var baselineRuns = new List<Dictionary<string, double>>();
        var currentRuns = new List<Dictionary<string, double>>();
        for (var round = 0; round < options.E2eRounds; round++)
        {
            var baselineFirst = round % 2 == 0;
            if (baselineFirst)
            {
                baselineRuns.Add(Collect(RunMatrix(baselineSide.Dir)));
                currentRuns.Add(Collect(RunMatrix(currentSide.Dir)));
            }
            else
            {
                currentRuns.Add(Collect(RunMatrix(currentSide.Dir)));
                baselineRuns.Add(Collect(RunMatrix(baselineSide.Dir)));
            }
        }

        var rows = new List<E2eRow>();
        foreach (var key in baselineRuns[0].Keys)
        {
            var baselineValues = baselineRuns.Select(run => run.TryGetValue(key, out var value) ? value : double.NaN).Where(value => !double.IsNaN(value)).ToList();
            var currentValues = currentRuns.Select(run => run.TryGetValue(key, out var value) ? value : double.NaN).Where(value => !double.IsNaN(value)).ToList();
            if (baselineValues.Count == 0 || currentValues.Count == 0)
            {
                continue;
            }

            var baselineMedian = Median(baselineValues);
            var currentMedian = Median(currentValues);
            var ratio = currentMedian / baselineMedian;
            // 端到端一栏的噪声底取 5%：判定批的跨批漂移可达数倍（.ai/state.md），单键 2–3 ms 的
            // 相对半极差在小样本下会低估噪声。这一栏只报方向，不进 perf-thresholds 判定表。
            var band = Math.Max(Math.Max(RelativeHalfRange(baselineValues), RelativeHalfRange(currentValues)), NoiseFloor * 2.5);
            var sampleNote = baselineValues.Count < 3 ? "（样本 <3 轮，仅参考）" : "";
            var (decidable, label) = Verdict(ratio, band);
            rows.Add(new E2eRow(key, baselineMedian, currentMedian, ratio, band, decidable, label, sampleNote));
        }

        return rows;
    }

    private static void PrintReport(KernelResult result, List<E2eRow>? e2eRows)
    {
        Console.WriteLine("");
        Console.WriteLine("================ ab-verify ================");
        Console.WriteLine($"段级 {result.Kernel}");
        Console.WriteLine(
            $"  基线 {Tool.Fixed(result.BaselineMedianMs, 4)} ms（末 {result.BaselineTail.Count} 轮）" +
                $" ↔ 当前 {Tool.Fixed(result.CurrentMedianMs, 4)} ms");
        Console.WriteLine($"  比值 {Tool.Fixed(result.Ratio, 4)}  噪声带 ±{Tool.Fixed(result.Band * 100, 2)}%  ⇒ {result.Label}");
        if (result.Band > 0.05)
        {
            Console.WriteLine("  注意：噪声带超过 5%，机器当前不安静；方向结论请在两批同向后采信（perf-test-system 5.x）。");
        }

        if (e2eRows is { Count: > 0 })
        {
            Console.WriteLine("端到端（--quick 口径，不进判定表，只用于同批方向）");
            foreach (var row in e2eRows)
            {
                var padded = row.Key.PadRight(34);
                Console.WriteLine(
                    $"  {padded} 基线 {Tool.Fixed(row.BaselineMs, 2)} ms ↔ 当前 {Tool.Fixed(row.CurrentMs, 2)} ms" +
                        $"  比值 {Tool.Fixed(row.Ratio, 3)} ±{Tool.Fixed(row.Band * 100, 1)}%  ⇒ {row.Label}{row.SampleNote}");
            }
        }

        Console.WriteLine("==========================================");
    }

    private static JsonObject ToJson(KernelResult result) => new()
    {
        ["kernel"] = result.Kernel,
        ["baseline"] = new JsonObject
        {
            ["commit"] = result.BaselineCommit,
            ["medianMs"] = result.BaselineMedianMs,
            ["tail"] = new JsonArray(result.BaselineTail.Select(value => (JsonNode)value).ToArray()),
        },
        ["current"] = new JsonObject
        {
            ["commit"] = result.CurrentCommit,
            ["medianMs"] = result.CurrentMedianMs,
            ["tail"] = new JsonArray(result.CurrentTail.Select(value => (JsonNode)value).ToArray()),
        },
        ["ratio"] = result.Ratio,
        ["band"] = result.Band,
        ["decidable"] = result.Decidable,
        ["label"] = result.Label,
    };

    private static JsonArray E2eToJson(List<E2eRow> rows)
    {
        var array = new JsonArray();
        foreach (var row in rows)
        {
            array.Add(new JsonObject
            {
                ["key"] = row.Key,
                ["baselineMs"] = row.BaselineMs,
                ["currentMs"] = row.CurrentMs,
                ["ratio"] = row.Ratio,
                ["band"] = row.Band,
                ["decidable"] = row.Decidable,
                ["label"] = row.Label,
                ["sampleNote"] = row.SampleNote,
            });
        }

        return array;
    }
}
