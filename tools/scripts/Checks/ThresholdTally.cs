// 阈值表判定分布核对：从 perf-thresholds.md 的两张表逐行读判定列，输出实测分布。
// 存在理由：判定分布此前是手写进审计行的（stop 21 / structure-limit 11 与实际 19 / 12 不符），
// 手写计数会随行数变化而静默失真。任何审计行引用分布时必须先跑本脚本取值。
//
// 用法：dotnet tools/scripts/threshold-tally.cs            # 打印分布
//       dotnet tools/scripts/threshold-tally.cs --check     # 与文档 §7 最后一行声明的分布比对，不一致 exit 1
using System.Globalization;
using System.Text.RegularExpressions;

internal static class ThresholdTally
{
    private static readonly string[] Verdicts = ["continue", "stop", "structure-limit", "review"];
    private const string NotApplicable = "首版不做";

    // 不参与判定的键（图标容器、Imaging、EXR）判定列写「观察（依据）」：不属于四态，单独统计。
    private const string Observe = "观察";

    public static int Run(string[] args)
    {
        var text = Tool.ReadText("perf-thresholds.md");
        var rows = ParseRows(text);

        var unknown = rows.Where(row => row.Verdict is null).ToList();
        if (unknown.Count > 0)
        {
            Console.Error.WriteLine("判定列无法识别：");
            foreach (var row in unknown)
            {
                Console.Error.WriteLine($"  L{row.Line} {row.Key} → \"{row.Judge}\"");
            }

            return Tool.Fail;
        }

        var tally = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var verdict in Verdicts)
        {
            tally[verdict] = 0;
        }

        tally[NotApplicable] = 0;
        tally[Observe] = 0;
        foreach (var row in rows)
        {
            tally[row.Verdict!]++;
        }

        var judged = rows.Count - tally[NotApplicable] - tally[Observe];
        var summary = $"行数 {rows.Count}（{judged} 行有判定 + {tally[NotApplicable]} 行「{NotApplicable}」+ {tally[Observe]} 行「{Observe}」）"
            + $"；stop {tally["stop"]} / structure-limit {tally["structure-limit"]} / review {tally["review"]} / continue {tally["continue"]}";

        Console.WriteLine(summary);
        foreach (var verdict in Verdicts)
        {
            var list = rows.Where(row => row.Verdict == verdict).ToList();
            if (list.Count == 0)
            {
                continue;
            }

            Console.WriteLine($"\n{verdict}（{list.Count}）");
            foreach (var row in list)
            {
                Console.WriteLine($"  L{row.Line.ToString(CultureInfo.InvariantCulture).PadLeft(3)} {row.Op}  {row.Key}");
            }
        }

        if (args.Contains("--check"))
        {
            // 文档 §7 的审计行会引用分布；核对最近一行里出现的四个数字是否本脚本一致。
            // 范围必须限制在 §7 小节内：§8/§9/§10 的历史复核行含同形态文本（如 2026-11-25 行的
            // 「stop 22 / structure-limit 14 / review 0 / continue 2 不变」），切到文末会把历史
            // 记载当成最新审计行，导致实测分布一变就假红（2026-11-27 第六十轮实测踩中）。
            var from = text.IndexOf("## 7.", StringComparison.Ordinal);
            var next = from < 0 ? -1 : text.IndexOf("\n## ", from + 1, StringComparison.Ordinal);
            var section7 = from < 0 ? "" : next < 0 ? text[from..] : text[from..next];
            var claims = Regex.Matches(section7, @"stop (\d+)[^\n]{0,40}?structure-limit (\d+)[^\n]{0,40}?review (\d+)[^\n]{0,40}?continue (\d+)");
            if (claims.Count == 0)
            {
                Console.Error.WriteLine("\n§7 未找到分布声明，无法核对");
                return Tool.Fail;
            }

            var last = claims[^1];
            var claimed = new Dictionary<string, int>(StringComparer.Ordinal)
            {
                ["stop"] = int.Parse(last.Groups[1].Value, CultureInfo.InvariantCulture),
                ["structure-limit"] = int.Parse(last.Groups[2].Value, CultureInfo.InvariantCulture),
                ["review"] = int.Parse(last.Groups[3].Value, CultureInfo.InvariantCulture),
                ["continue"] = int.Parse(last.Groups[4].Value, CultureInfo.InvariantCulture),
            };
            var mismatched = Verdicts.Where(verdict => claimed[verdict] != tally[verdict]).ToList();
            if (mismatched.Count > 0)
            {
                Console.Error.WriteLine("\n§7 最后一行声明的分布与实测不一致：");
                foreach (var verdict in mismatched)
                {
                    Console.Error.WriteLine($"  {verdict}: 声明 {claimed[verdict]}，实测 {tally[verdict]}");
                }

                return Tool.Fail;
            }

            Console.WriteLine("\n§7 分布声明与实测一致");
        }

        return Tool.Ok;
    }

    private static List<(int Line, string Key, string Op, string? Verdict, string Judge)> ParseRows(string text)
    {
        var lines = text.Split('\n');
        var mode = 0;
        var rows = new List<(int Line, string Key, string Op, string? Verdict, string Judge)>();

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].TrimEnd('\r');
            if (Regex.IsMatch(line, "^## 1\\. 解码"))
            {
                mode = 1;
                continue;
            }

            if (Regex.IsMatch(line, "^## 2\\. 编码"))
            {
                mode = 2;
                continue;
            }

            if (Regex.IsMatch(line, "^## 3\\."))
            {
                mode = 0;
                continue;
            }

            if (mode == 0)
            {
                continue;
            }

            if (!line.StartsWith("| ", StringComparison.Ordinal) || line.Contains("基准键", StringComparison.Ordinal))
            {
                continue;
            }

            if (Regex.IsMatch(line, @"^\|[-| ]+\|$"))
            {
                continue;
            }

            var cells = line.Split('|');
            if (cells.Length < 7)
            {
                continue;
            }

            var key = cells[1].Trim();
            var judge = cells[6].Replace("**", "").Trim();
            var verdict = Verdicts.FirstOrDefault(v => judge.StartsWith(v, StringComparison.Ordinal))
                ?? (judge.StartsWith(NotApplicable, StringComparison.Ordinal)
                    ? NotApplicable
                    : judge.StartsWith(Observe, StringComparison.Ordinal) ? Observe : null);
            rows.Add((i + 1, key, mode == 1 ? "dec" : "enc", verdict, judge.Length > 40 ? judge[..40] : judge));
        }

        return rows;
    }
}
