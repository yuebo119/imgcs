// 文件规模门禁（ADR-022 决策 4）。
// 规则：src 下单文件超过 400 行即红；存量超限文件由 tools/file-size-baseline.txt 放行，
// 但行数不得超过基线值（只许收敛，不许继续膨胀）。
// 用法：
//   dotnet tools/scripts/file-size-check.cs            报告模式（列出超限与基线状态）
//   dotnet tools/scripts/file-size-check.cs --write-baseline  生成基线
//   dotnet tools/scripts/file-size-check.cs --check    门禁模式（违规 exit 1）
using System.Globalization;

internal static class FileSizeCheck
{
    public const int Limit = 400;
    public const string SrcRoot = "src";
    public const string BaselinePath = "tools/file-size-baseline.txt";

    public static int Run(string[] args)
    {
        var writeBaseline = args.Contains("--write-baseline");
        var checkOnly = args.Contains("--check");

        var oversized = Tool.WalkCs(SrcRoot)
            .Select(path => (Path: Tool.Rel(path), Lines: LineCount(path)))
            .Where(entry => entry.Lines > Limit)
            .OrderByDescending(entry => entry.Lines)
            .ToList();

        if (writeBaseline)
        {
            var content = string.Join(
                '\n',
                [
                    "# 文件规模基线（ADR-022 决策 4）",
                    "# 格式：路径<TAB>当前行数。只许收敛：改动后的行数不得超过此处记录。",
                    .. oversized.Select(entry => $"{entry.Path}\t{entry.Lines}"),
                    "",
                ]);
            Tool.WriteText(BaselinePath, content);
            Console.WriteLine($"已写入 {BaselinePath}（{oversized.Count} 个超限文件）");
            return Tool.Ok;
        }

        var baseline = new Dictionary<string, int>(StringComparer.Ordinal);
        if (File.Exists(BaselinePath))
        {
            foreach (var rawLine in Tool.ReadText(BaselinePath).Split('\n'))
            {
                var line = rawLine.TrimEnd('\r');
                if (line.StartsWith('#') || line.Trim().Length == 0)
                {
                    continue;
                }

                var parts = line.Split('\t');
                if (parts.Length > 1 && parts[0].Length > 0)
                {
                    baseline[parts[0].Trim()] = int.Parse(parts[1], CultureInfo.InvariantCulture);
                }
            }
        }

        var violations = new List<string>();
        foreach (var entry in oversized)
        {
            if (!baseline.TryGetValue(entry.Path, out var cap))
            {
                violations.Add($"新增超限文件：{entry.Path}（{entry.Lines} 行，上限 {Limit}）");
            }
            else if (entry.Lines > cap)
            {
                violations.Add($"超限文件继续膨胀：{entry.Path}（{entry.Lines} 行，基线 {cap}）");
            }
        }

        if (!checkOnly)
        {
            Console.WriteLine($"文件规模报告（上限 {Limit} 行）");
            foreach (var entry in oversized)
            {
                var state = !baseline.TryGetValue(entry.Path, out var cap)
                    ? "未登记"
                    : entry.Lines > cap ? "膨胀" : $"基线 {cap}";
                Console.WriteLine($"  {entry.Lines}  {entry.Path}  [{state}]");
            }

            Console.WriteLine($"超限文件 {oversized.Count} 个，违规 {violations.Count} 个");
        }

        if (checkOnly && violations.Count > 0)
        {
            foreach (var violation in violations)
            {
                Console.Error.WriteLine(violation);
            }

            return Tool.Fail;
        }

        if (checkOnly)
        {
            Console.WriteLine($"文件规模通过（超限 {oversized.Count} 个，均在基线内）");
        }

        return Tool.Ok;
    }

    private static int LineCount(string path) =>
        Tool.ReadText(path).Replace("\r\n", "\n").Split('\n').Length;
}
