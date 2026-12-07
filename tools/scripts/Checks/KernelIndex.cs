// 内核登记表生成与校验（ADR-009 验证体系 V5）。
//
// 做两件事：
// 1. 扫描 src/**/Kernels/*.cs 的文件头 `// kernel: <id>` 与 `// falsified: <BL 列表 | none>`；
// 2. 生成 docs/kernel-registry.md 并校验：
//    - 每个内核文件都有且只有一行 kernel / falsified；
//    - kernel 标识唯一且形如 `格式.段[.子段]`；
//    - 列表里的每个 BL 编号都存在于 perf-falsified-index.json（台账与代码不脱钩）。
//
// 用法：
//   dotnet tools/scripts/kernel-index.cs            重新生成 docs/kernel-registry.md
//   dotnet tools/scripts/kernel-index.cs --check    只校验（文件头合法 + 磁盘内容与生成结果一致），不写盘
//
// 退出码：0 校验通过 / 1 校验失败 / 2 用法错误。
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

internal static class KernelIndex
{
    public const string RegistryPath = "docs/kernel-registry.md";
    public const string FalsifiedIndexPath = "perf-falsified-index.json";

    private static readonly Regex KernelLinePattern = new(@"^\s*//\s*kernel:\s*(\S+)\s*$");
    private static readonly Regex FalsifiedLinePattern = new(@"^\s*//\s*falsified:\s*(.+?)\s*$");
    private static readonly Regex KernelIdPattern = new(@"^[a-z0-9]+(?:-[a-z0-9]+)*(?:\.[a-z0-9]+(?:-[a-z0-9]+)*)+$");
    private static readonly Regex BlIdPattern = new(@"^BL-[0-9]+$");

    public static int Run(string[] args)
    {
        var checkOnly = args.Contains("--check");
        var unknownArgs = args.Where(arg => arg != "--check").ToList();
        if (unknownArgs.Count > 0)
        {
            Console.Error.WriteLine($"kernel-index: 未知参数 {string.Join(" ", unknownArgs)}");
            Console.Error.WriteLine("用法：dotnet tools/scripts/kernel-index.cs [--check]");
            return Tool.Usage;
        }

        string content;
        List<string> errors;
        List<(string Kernel, string File, List<string> Falsified)> entries;
        try
        {
            (content, errors, entries) = Build();
        }
        catch (InvalidOperationException error)
        {
            Console.Error.WriteLine($"kernel-index: {error.Message}");
            return Tool.Fail;
        }
        if (errors.Count > 0)
        {
            foreach (var error in errors)
            {
                Console.Error.WriteLine($"kernel-index: {error}");
            }

            return Tool.Fail;
        }

        if (checkOnly)
        {
            if (!File.Exists(RegistryPath))
            {
                Console.Error.WriteLine($"kernel-index: docs/kernel-registry.md 不存在，先运行 dotnet tools/scripts/kernel-index.cs");
                return Tool.Fail;
            }

            var current = Tool.ReadText(RegistryPath).Replace("\r\n", "\n");
            if (current != content)
            {
                Console.Error.WriteLine("kernel-index: docs/kernel-registry.md 与源码文件头不一致，运行 dotnet tools/scripts/kernel-index.cs 重新生成");
                return Tool.Fail;
            }

            Console.WriteLine($"kernel-index: 通过（{entries.Count} 个内核，文件头与登记表一致）");
            return Tool.Ok;
        }

        Tool.WriteText(RegistryPath, content);
        Console.WriteLine($"kernel-index: 已写入 docs/kernel-registry.md（{entries.Count} 个内核）");
        return Tool.Ok;
    }

    private static List<string> ListKernelFiles(string dir, bool insideKernels = false)
    {
        var found = new List<string>();
        foreach (var sub in Directory.EnumerateDirectories(dir))
        {
            var name = Path.GetFileName(sub);
            if (name is "bin" or "obj")
            {
                continue;
            }

            found.AddRange(ListKernelFiles(sub, insideKernels || name == "Kernels"));
        }

        if (insideKernels)
        {
            found.AddRange(
                Directory.EnumerateFiles(dir)
                    .Where(file => file.EndsWith(".cs", StringComparison.Ordinal))
                    .Select(file => file.Replace('\\', '/')));
        }

        return found;
    }

    private static HashSet<string> LoadFalsifiedIds()
    {
        if (!File.Exists(FalsifiedIndexPath))
        {
            throw new InvalidOperationException($"找不到 {FalsifiedIndexPath}");
        }

        // 索引文件带 BOM，解析前必须剥掉。
        var text = Tool.ReadText(FalsifiedIndexPath).TrimStart('\uFEFF');
        var index = JsonNode.Parse(text);
        if (index?["entries"] is not JsonArray entries)
        {
            throw new InvalidOperationException("perf-falsified-index.json 缺少 entries 数组");
        }

        return entries
            .Select(entry => entry?["id"]?.GetValue<string>() ?? "")
            .Where(id => id.Length > 0)
            .ToHashSet(StringComparer.Ordinal);
    }

    private static (string Kernel, string File, List<string> Falsified)? ParseHeaders(string file, HashSet<string> knownBlIds, List<string> errors)
    {
        var lines = Tool.ReadText(file).Replace("\r\n", "\n").Split('\n');
        var kernelHits = new List<string>();
        var falsifiedHits = new List<string>();
        foreach (var line in lines)
        {
            var kernelMatch = KernelLinePattern.Match(line);
            if (kernelMatch.Success)
            {
                kernelHits.Add(kernelMatch.Groups[1].Value);
            }

            var falsifiedMatch = FalsifiedLinePattern.Match(line);
            if (falsifiedMatch.Success)
            {
                falsifiedHits.Add(falsifiedMatch.Groups[1].Value);
            }
        }

        var rel = Tool.Rel(file);
        if (kernelHits.Count != 1)
        {
            errors.Add($"{rel}：kernel 行应为 1 行，实际 {kernelHits.Count} 行");
        }

        if (falsifiedHits.Count != 1)
        {
            errors.Add($"{rel}：falsified 行应为 1 行，实际 {falsifiedHits.Count} 行");
        }

        if (kernelHits.Count != 1 || falsifiedHits.Count != 1)
        {
            return null;
        }

        var kernel = kernelHits[0];
        if (!KernelIdPattern.IsMatch(kernel))
        {
            errors.Add($"{rel}：kernel 标识 \"{kernel}\" 不符合 格式.段[.子段] 形态");
        }

        var raw = falsifiedHits[0];
        var falsified = new List<string>();
        if (raw != "none")
        {
            falsified = raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).ToList();
            foreach (var id in falsified)
            {
                if (!BlIdPattern.IsMatch(id))
                {
                    errors.Add($"{rel}：falsified 项 \"{id}\" 不是 BL-<数字>");
                }
                else if (!knownBlIds.Contains(id))
                {
                    errors.Add($"{rel}：falsified 引用的 {id} 不存在于 perf-falsified-index.json");
                }
            }
        }

        return (kernel, rel, falsified);
    }

    private static (string Content, List<string> Errors, List<(string Kernel, string File, List<string> Falsified)> Entries) Build()
    {
        var kernelFiles = ListKernelFiles("src");
        kernelFiles.Sort(StringComparer.Ordinal);
        if (kernelFiles.Count == 0)
        {
            throw new InvalidOperationException("src/**/Kernels 下没有找到任何 .cs 文件");
        }

        var knownBlIds = LoadFalsifiedIds();
        var errors = new List<string>();
        var entries = new List<(string Kernel, string File, List<string> Falsified)>();
        var seen = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var file in kernelFiles)
        {
            var entry = ParseHeaders(file, knownBlIds, errors);
            if (entry is null)
            {
                continue;
            }

            if (seen.TryGetValue(entry.Value.Kernel, out var existing))
            {
                errors.Add($"kernel 标识重复：{entry.Value.Kernel} 出现于 {existing} 与 {entry.Value.File}");
                continue;
            }

            seen[entry.Value.Kernel] = entry.Value.File;
            entries.Add(entry.Value);
        }

        entries.Sort((left, right) => string.Compare(left.Kernel, right.Kernel, StringComparison.InvariantCulture));

        var lines = new List<string>
        {
            "# 内核登记表",
            "",
            "> 由 `dotnet tools/scripts/kernel-index.cs` 从 `src/**/Kernels/*.cs` 的文件头生成，勿手改。",
            "> `falsified` 列是该内核已实测过的死路与下界编号，单一事实源是 `perf-falsified-index.json`；",
            "> `dotnet tools/scripts/kernel-index.cs --check` 校验文件头、编号可查与生成结果一致（ADR-009 验证体系 V5）。",
            "",
            $"共 {entries.Count} 个内核，{entries.Count(entry => entry.Falsified.Count > 0)} 个带已证伪记录，" +
                $"引用 {entries.SelectMany(entry => entry.Falsified).Distinct(StringComparer.Ordinal).Count()} 个不同的 BL 编号。",
            "",
            "| kernel | 文件 | falsified |",
            "|---|---|---|",
        };
        lines.AddRange(entries.Select(entry =>
            $"| `{entry.Kernel}` | `{entry.File}` | {(entry.Falsified.Count == 0 ? "—" : string.Join(" ", entry.Falsified))} |"));
        lines.Add("");
        return (string.Join('\n', lines), errors, entries);
    }
}
