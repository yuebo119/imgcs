// 命名与职责门禁（ADR-022 决策 4）。
// 规则：文件名基名必须等于文件内某个顶层类型名，或以「类型名.」为前缀（同类型按职责分片）。
// 存量违规由 tools/naming-baseline.txt 放行；新增违规 exit 1。
// 用法：
//   dotnet tools/scripts/naming-check.cs                报告模式
//   dotnet tools/scripts/naming-check.cs --write-baseline  生成基线
//   dotnet tools/scripts/naming-check.cs --check        门禁模式
using System.Globalization;
using System.Text.RegularExpressions;

internal static class NamingCheck
{
    public const string SrcRoot = "src";
    public const string BaselinePath = "tools/naming-baseline.txt";

    private static readonly HashSet<string> Exceptions = new(StringComparer.Ordinal)
    {
        "AssemblyInfo.cs",
        "GlobalUsings.cs",
    };

    // 聚合文件约定：一个文件承载一族类型（选项、枚举、常量）。基名以这些后缀结尾时跳过。
    private static readonly string[] AggregateSuffixes = ["Types", "Options", "Enums", "Constants"];

    private static readonly Regex TypePattern = new(
        @"^[ \t]*(?:(?:public|internal|private|protected|static|sealed|abstract|readonly|partial|ref|unsafe|new|file)\s+)*(?:class|struct|interface|enum|record)\s+([A-Za-z_][A-Za-z0-9_]*)",
        RegexOptions.Multiline);

    public static int Run(string[] args)
    {
        var writeBaseline = args.Contains("--write-baseline");
        var checkOnly = args.Contains("--check");

        var violations = new List<(string Path, string Stem, List<string> Types)>();
        foreach (var path in Tool.WalkCs(SrcRoot))
        {
            var name = Path.GetFileName(path);
            if (Exceptions.Contains(name) || name.EndsWith(".g.cs", StringComparison.Ordinal))
            {
                continue;
            }

            var stem = name[..^3];
            if (AggregateSuffixes.Any(suffix => stem.EndsWith(suffix, StringComparison.Ordinal)))
            {
                continue;
            }

            var text = Tool.ReadText(path);
            var types = TypePattern.Matches(text).Select(match => match.Groups[1].Value).ToList();
            if (types.Count == 0)
            {
                continue;
            }

            if (!types.Any(type => type == stem || stem.StartsWith(type + ".", StringComparison.Ordinal)))
            {
                violations.Add((Tool.Rel(path), stem, types.Distinct(StringComparer.Ordinal).ToList()));
            }
        }

        violations.Sort((left, right) => string.Compare(left.Path, right.Path, StringComparison.InvariantCulture));

        if (writeBaseline)
        {
            var content = string.Join(
                '\n',
                [
                    "# 命名门禁基线（ADR-022 决策 4）",
                    "# 格式：路径。存量违规放行；新增文件不在此列时必须满足命名规则。",
                    .. violations.Select(entry => entry.Path),
                    "",
                ]);
            Tool.WriteText(BaselinePath, content);
            Console.WriteLine($"已写入 {BaselinePath}（{violations.Count} 个存量违规）");
            return Tool.Ok;
        }

        var baseline = new HashSet<string>(StringComparer.Ordinal);
        if (File.Exists(BaselinePath))
        {
            foreach (var rawLine in Tool.ReadText(BaselinePath).Split('\n'))
            {
                var line = rawLine.TrimEnd('\r');
                if (line.StartsWith('#') || line.Trim().Length == 0)
                {
                    continue;
                }

                baseline.Add(line.Trim());
            }
        }

        var fresh = violations.Where(entry => !baseline.Contains(entry.Path)).ToList();

        if (!checkOnly)
        {
            Console.WriteLine($"命名报告（新增违规 {fresh.Count} 个，存量 {violations.Count} 个）");
            foreach (var entry in fresh)
            {
                Console.WriteLine($"  新增：{entry.Path}  基名 {entry.Stem}，文件内类型 {string.Join(", ", entry.Types)}");
            }
        }

        if (checkOnly && fresh.Count > 0)
        {
            foreach (var entry in fresh)
            {
                Console.Error.WriteLine($"命名违规：{entry.Path}（基名 {entry.Stem} 不匹配类型 {string.Join(", ", entry.Types)}）");
            }

            return Tool.Fail;
        }

        if (checkOnly)
        {
            Console.WriteLine($"命名通过（存量违规 {baseline.Count} 个已登记）");
        }

        return Tool.Ok;
    }
}
