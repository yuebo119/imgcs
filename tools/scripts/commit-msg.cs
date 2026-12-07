#!/usr/bin/env dotnet
// NR-06 提交信息门禁（git commit-msg 钩子的 C# 实现）。
// 消息正文出现对照实现名称即拒绝提交。
// 名单：tools/forbidden-names.txt（与 name-scan 共用，单一事实源）
// 依据：docs/compliance.md CR-07（允许位置不含提交信息）、NR-06
#:property PublishAot=false
#:include Shared/*.cs

using System.Text.RegularExpressions;

Tool.EnterRepo();

var messageFile = args.Length > 0 ? args[0] : "";
if (messageFile.Length == 0 || !File.Exists(messageFile))
{
    return 0;
}

const string list = "tools/forbidden-names.txt";
if (!File.Exists(list))
{
    return 0;
}

var names = Tool.ReadText(list)
    .Replace("\r\n", "\n")
    .Split('\n')
    .Select(line => line.Trim())
    .Where(line => line.Length > 0 && !line.StartsWith('#'))
    .Select(Regex.Escape)
    .ToList();
if (names.Count == 0)
{
    return 0;
}

// 旧实现用 grep -inE：大小写不敏感的扩展正则。
var pattern = new Regex(string.Join("|", names), RegexOptions.IgnoreCase);
var lines = Tool.ReadText(messageFile).Replace("\r\n", "\n").Split('\n');
var hits = new List<string>();
for (var i = 0; i < lines.Length; i++)
{
    if (pattern.IsMatch(lines[i]))
    {
        hits.Add($"{i + 1}:{lines[i]}");
    }
}

if (hits.Count == 0)
{
    return 0;
}

Console.Error.WriteLine("提交被拒绝：提交信息含对照实现名称（NR-06）。");
foreach (var hit in hits)
{
    Console.Error.WriteLine($"  命中行 {hit}");
}

Console.Error.WriteLine("改用代称：对照实现 / 外部真值解码器 / 真值工具 / 对照库 / 基准项目。");
Console.Error.WriteLine("代称表：docs/compliance.md 1.1；允许出现名称的位置：同文件 CR-07。");
return 1;
