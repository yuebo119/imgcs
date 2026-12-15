// NR-06 机械载体：对照实现名称不得出现在提交信息与源码/文档正文。
//
// 允许位置（docs/compliance.md CR-07）：许可声明（THIRD-PARTY-NOTICES.md）、
// 语料来源登记（docs/corpus-registry.md）、bench 树、tests 对拍、tools/aot-probe、
// 报告图表的一次性代称映射（tools/report-chart）。待迁移后随迁移同步。
// 例外：docs/compliance-log.md 是违规事件记录，名称是被记录的对象本身；
// tools/forbidden-names.txt 是名单单一事实源（检测器的规则表，属必需自引用）。
//
// 用法：dotnet tools/scripts/name-scan.cs    退出码 0 = 零命中
// 历史：2026-11-22 之前靠人工 grep，三次漏扫（范围锚在近期提交、只看 subject、只看 src/），
// 因此固化成脚本并接进 verify。
// 扫描范围：提交信息取 `git log --all --format=%B` 全历史；正文只取当前树
// （src docs tools perf-thresholds.md README.md AGENTS.md perf-falsified-index.json，排除 CR-07 允许文件）。
// 不覆盖：历史 blob 中的文档正文与 bench/tests 树。历史 blob 需用全量 diff 另查
// （2026-12-06 发布前审计用过此法，方法见交付报告；bench/tests 属 CR-07 允许位置，不在本脚本范围）。
using System.Text.RegularExpressions;

internal static class NameScan
{
    public const string ListPath = "tools/forbidden-names.txt";

    public static int Run(string[] args)
    {
        if (!File.Exists(ListPath))
        {
            Console.Error.WriteLine($"缺少名单文件 {ListPath}");
            return Tool.Usage;
        }

        var names = Tool.ReadText(ListPath)
            .Replace("\r\n", "\n")
            .Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.Length > 0 && !line.StartsWith('#'))
            .Select(Regex.Escape)
            .ToList();
        if (names.Count == 0)
        {
            Console.Error.WriteLine($"名单文件 {ListPath} 为空");
            return Tool.Usage;
        }

        var regex = new Regex(string.Join("|", names));

        // 预防层自检：提交时钩子是否已安装（未装则只有事后扫描，拦不住新提交）。
        var (hooksCode, hooksPath, _) = Tool.Run("git", ["config", "--get", "core.hooksPath"]);
        if (hooksCode != 0 || hooksPath.Trim() != "tools/githooks")
        {
            Console.WriteLine("警告：core.hooksPath 未指向 tools/githooks，提交时无拦截（安装：git config core.hooksPath tools/githooks）");
        }

        var fail = false;

        Console.WriteLine("== 提交信息（全历史，含正文）==");
        var (_, logText, _) = Tool.Run("git", ["log", "--all", "--format=%B"]);
        var messageHits = logText
            .Split('\n')
            .Count(line => regex.IsMatch(line.TrimEnd('\r')));
        if (messageHits != 0)
        {
            Console.WriteLine($"命中 {messageHits} 行，涉及提交：");
            var (_, commits, _) = Tool.Run("git", ["log", "--all", "--format=%h %s"]);
            foreach (var rawLine in commits.Split('\n'))
            {
                var line = rawLine.TrimEnd('\r');
                if (line.Length == 0)
                {
                    continue;
                }

                var sha = line.Split(' ')[0];
                var (_, body, _) = Tool.Run("git", ["log", "-1", "--format=%B", sha]);
                var count = body.Split('\n').Count(bodyLine => regex.IsMatch(bodyLine.TrimEnd('\r')));
                if (count != 0)
                {
                    Console.WriteLine($"  {line}");
                }
            }

            fail = true;
        }
        else
        {
            Console.WriteLine("零命中");
        }

        Console.WriteLine("== 源码与文档正文 ==");
        // README 性能节的对照代称映射按 CR-07 允许；扫描前剔除标记区段，其余 README 正文照常扫描。
        var readmeScan = BuildReadmeScan();
        var bodyHits = new List<string>();
        var (grepCode, grepText, _) = Tool.Run(
            "git",
            [
                "grep", "-nEI", string.Join("|", names), "--",
                "src", "docs", "tools", "perf-thresholds.md", "AGENTS.md", "perf-falsified-index.json",
                ":!THIRD-PARTY-NOTICES.md", ":!docs/corpus-registry.md", ":!docs/compliance-log.md",
                ":!docs/decisions/ADR-035-reference-packages-fetch.md",
                ":!tools/aot-probe", ":!tools/report-chart.mjs", ":!tools/scripts/Checks/ReportChart.cs", ":!tools/forbidden-names.txt",
                ":!tools/scripts/Checks/FetchRefs.cs",
            ]);
        if (grepCode == 0)
        {
            bodyHits.AddRange(grepText.Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.Length > 0));
        }

        bodyHits.AddRange(readmeScan.Where(line => regex.IsMatch(line)));

        if (bodyHits.Count > 0)
        {
            foreach (var hit in bodyHits)
            {
                Console.WriteLine(hit);
            }

            fail = true;
        }
        else
        {
            Console.WriteLine("零命中");
        }

        if (!fail)
        {
            Console.WriteLine("NR-06 扫描通过");
            return Tool.Ok;
        }

        Console.Error.WriteLine("NR-06 扫描未通过：先按 CR-07 判断该位置是否允许，否则改为代称");
        return Tool.Fail;
    }

    private static List<string> BuildReadmeScan()
    {
        if (!File.Exists("README.md"))
        {
            return [];
        }

        var lines = Tool.ReadText("README.md").Replace("\r\n", "\n").Split('\n');
        var scanned = new List<string>();
        var skip = false;
        for (var i = 0; i < lines.Length; i++)
        {
            if (lines[i].Contains("<!-- name-scan: allowed start -->", StringComparison.Ordinal))
            {
                skip = true;
                continue;
            }

            if (lines[i].Contains("<!-- name-scan: allowed end -->", StringComparison.Ordinal))
            {
                skip = false;
                continue;
            }

            if (!skip)
            {
                scanned.Add($"README.md:{i + 1}:{lines[i]}");
            }
        }

        return scanned;
    }
}
