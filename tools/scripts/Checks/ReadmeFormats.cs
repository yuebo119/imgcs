// README 格式清单与能力矩阵的一致性门禁。
// 事实源：docs/capability-matrix.md（由 CodecCapabilityTable 生成，见 ADR-022）。
// 校验两处手写清单：`- N 种格式：...` 与 `## 格式支持` 表的第一列。
// 只解析固定表头，不做自然语言理解；表头改动会让本检查报「未找到」，属预期。
using System.Text.RegularExpressions;

internal static class ReadmeFormats
{
    private const string MatrixPath = "docs/capability-matrix.md";
    private const string ReadmePath = "README.md";

    public static int Run(string[] args)
    {
        if (!File.Exists(MatrixPath) || !File.Exists(ReadmePath))
        {
            Console.Error.WriteLine($"缺少 {MatrixPath} 或 {ReadmePath}");
            return Tool.Fail;
        }

        var matrix = ParseTable(Tool.ReadText(MatrixPath), "| 格式 | 解码能力 | 编码能力 | 选项效果 |");
        var readmeTable = ParseTable(Tool.ReadText(ReadmePath), "| 格式 | 解码 | 编码 |");
        if (matrix.Count == 0 || readmeTable.Count == 0)
        {
            Console.Error.WriteLine("未解析到格式表：检查表头是否被改动（能力矩阵 / README 格式支持）。");
            return Tool.Fail;
        }

        var problems = new List<string>();
        var expected = new HashSet<string>(matrix, StringComparer.OrdinalIgnoreCase);
        var actual = new HashSet<string>(readmeTable, StringComparer.OrdinalIgnoreCase);
        foreach (var name in expected.Except(actual, StringComparer.OrdinalIgnoreCase))
        {
            problems.Add($"README 格式表缺少 {name}");
        }

        foreach (var name in actual.Except(expected, StringComparer.OrdinalIgnoreCase))
        {
            problems.Add($"README 格式表多出 {name}（能力矩阵无此格式）");
        }

        // `- N 种格式：A、B、...。`
        var line = Tool.ReadText(ReadmePath).Replace("\r\n", "\n").Split('\n')
            .FirstOrDefault(item => Regex.IsMatch(item, @"^-\s*\d+\s*种格式："));
        if (line is not null)
        {
            var match = Regex.Match(line, @"^-\s*(\d+)\s*种格式：(.+?)。");
            if (!match.Success)
            {
                problems.Add("`- N 种格式：...` 行无法解析（缺少句末句号或列表为空）");
            }
            else
            {
                var count = int.Parse(match.Groups[1].Value);
                var listed = match.Groups[2].Value
                    .Split('、', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (count != matrix.Count || listed.Count != matrix.Count)
                {
                    problems.Add($"格式数量不一致：README 写 {count}、列出 {listed.Count}，能力矩阵 {matrix.Count}");
                }

                foreach (var name in expected.Except(listed, StringComparer.OrdinalIgnoreCase))
                {
                    problems.Add($"`- N 种格式` 清单缺少 {name}");
                }

                foreach (var name in listed.Except(expected, StringComparer.OrdinalIgnoreCase))
                {
                    problems.Add($"`- N 种格式` 清单多出 {name}");
                }
            }
        }
        else
        {
            problems.Add("README 未找到 `- N 种格式：...` 行");
        }

        if (problems.Count == 0)
        {
            Console.WriteLine($"README 格式清单一致（{matrix.Count} 个格式）");
            return Tool.Ok;
        }

        foreach (var problem in problems)
        {
            Console.Error.WriteLine($"格式清单不一致：{problem}");
        }

        Console.Error.WriteLine("格式增减时同步 README 两处清单；能力矩阵改代码表后运行 capability-matrix.cs --write。");
        return Tool.Fail;
    }

    private static List<string> ParseTable(string text, string header)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var started = false;
        var rows = new List<string>();
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (!started)
            {
                if (line == header)
                {
                    started = true;
                }

                continue;
            }

            if (!line.StartsWith('|'))
            {
                break;
            }

            if (line.StartsWith("|---", StringComparison.Ordinal))
            {
                continue;
            }

            var cells = line.Trim('|').Split('|');
            if (cells.Length > 0 && cells[0].Trim().Length > 0)
            {
                rows.Add(cells[0].Trim());
            }
        }

        return rows;
    }
}
