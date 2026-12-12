#!/usr/bin/env dotnet
// 提交信息门禁（git commit-msg 钩子的 C# 实现）。
// 检查三件事：NR-06 对照实现名称、`类型：描述` 格式、perf/src 提交的附加字段。
// 名单：tools/forbidden-names.txt（与 name-scan 共用，单一事实源）
// 依据：docs/compliance.md CR-07（名称）、项目 AGENTS.md 提交规范（格式与字段）
#:property PublishAot=false
#:include Shared/*.cs

using System.Text.RegularExpressions;

Tool.EnterRepo();

var messageFile = args.Length > 0 ? args[0] : "";
if (messageFile.Length == 0 || !File.Exists(messageFile))
{
    return 0;
}

var text = Tool.ReadText(messageFile).Replace("\r\n", "\n");
var lines = text.Split('\n');
var problems = new List<string>();

// 1) NR-06：提交信息不含对照实现名称。
var list = "tools/forbidden-names.txt";
if (File.Exists(list))
{
    var names = Tool.ReadText(list)
        .Replace("\r\n", "\n")
        .Split('\n')
        .Select(line => line.Trim())
        .Where(line => line.Length > 0 && !line.StartsWith('#'))
        .Select(Regex.Escape)
        .ToList();
    if (names.Count > 0)
    {
        // 旧实现用 grep -inE：大小写不敏感的扩展正则。
        var pattern = new Regex(string.Join("|", names), RegexOptions.IgnoreCase);
        for (var i = 0; i < lines.Length; i++)
        {
            if (pattern.IsMatch(lines[i]))
            {
                problems.Add($"第 {i + 1} 行含对照实现名称（NR-06）：{lines[i]}");
            }
        }
    }
}

// 2) 格式：`类型：描述`。合并与回滚提交不适用。
var first = lines.Length > 0 ? lines[0].Trim() : "";
var isMergeOrRevert = first.StartsWith("Merge ", StringComparison.Ordinal)
    || first.StartsWith("Revert ", StringComparison.Ordinal);
var type = "";
if (!isMergeOrRevert)
{
    var sep = first.IndexOf('：');
    if (sep <= 0 || sep == first.Length - 1 || first[(sep + 1)..].Trim().Length == 0)
    {
        problems.Add("首行必须是 `类型：描述`（中文冒号，描述非空）");
    }
    else
    {
        type = first[..sep];
        string[] allowed = ["feat", "fix", "perf", "docs", "test", "refactor", "chore", "ci", "api-baseline"];
        if (!allowed.Contains(type, StringComparer.Ordinal))
        {
            problems.Add($"未知类型 `{type}`；允许：{string.Join(" / ", allowed)}");
        }
    }
}

// 3) src/ 变更必须在正文说明依据；perf 提交必须带四项。
var (gitCode, gitOut, _) = Tool.Run("git", ["diff", "--cached", "--name-only"], null, 0, null);
var staged = gitCode == 0
    ? gitOut.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries)
    : [];
var body = string.Join("\n", lines.Skip(1));

if (!isMergeOrRevert && type.Length > 0 && staged.Any(path => path.StartsWith("src/", StringComparison.Ordinal)))
{
    var basis = new Regex(@"ADR-\d+|RFC\s*\d+|T\.\d+|§\s*\d|docs/|规范", RegexOptions.IgnoreCase);
    if (!basis.IsMatch(body))
    {
        problems.Add("改动 src/ 的提交必须在正文说明依据（ADR 编号、规范章节或 docs/ 路径）");
    }
}

if (!isMergeOrRevert && type == "perf")
{
    string[] keys = ["基准键", "同批比值", "产物哈希", "阈值"];
    var missing = keys.Where(key => !body.Contains(key, StringComparison.Ordinal)).ToList();
    if (missing.Count > 0)
    {
        problems.Add($"perf 提交缺少字段：{string.Join("、", missing)}（需要基准键 / 同批比值 / 产物哈希 / 阈值）");
    }
}

if (problems.Count == 0)
{
    return 0;
}

Console.Error.WriteLine("提交被拒绝：");
foreach (var problem in problems)
{
    Console.Error.WriteLine($"  - {problem}");
}

Console.Error.WriteLine("规则：项目 AGENTS.md 提交规范；名称代称表：docs/compliance.md 1.1。");
return 1;
