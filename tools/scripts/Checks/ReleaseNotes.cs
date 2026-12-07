// 发布说明提取：从 CHANGELOG.md 取指定版本的节，供 GitHub Release body 使用。
// 本地预览与 CI 走同一实现，避免两套提取逻辑漂移。
//
// 用法：
//   dotnet tools/scripts/release-notes.cs --version 0.1.0 --check              仅校验节存在且非空
//   dotnet tools/scripts/release-notes.cs --version 0.1.0 --write body.md      写出正文
// 版本匹配忽略 v 前缀：标题 `## v0.1.0（2026-12-06）` 与 `--version 0.1.0` 等价。
using System.Text;
using System.Text.RegularExpressions;

internal static class ReleaseNotes
{
    public static int Run(string[] args)
    {
        string? Arg(string name, string? fallback = null)
        {
            var index = Array.IndexOf(args, name);
            return index >= 0 && index + 1 < args.Length ? args[index + 1] : fallback;
        }

        var version = Arg("--version") ?? "";
        if (version.StartsWith('v'))
        {
            version = version[1..];
        }
        var output = Arg("--write");
        var check = args.Contains("--check");
        if (version.Length == 0)
        {
            Console.Error.WriteLine("用法：dotnet tools/scripts/release-notes.cs --version X.Y.Z [--write <path>] [--check]");
            return Tool.Usage;
        }

        if (!check && output is null)
        {
            Console.Error.WriteLine("至少指定 --check 或 --write <path>");
            return Tool.Usage;
        }

        var lines = Tool.ReadText("CHANGELOG.md").Replace("\r\n", "\n").Split('\n');
        var heading = new Regex($@"^##\s+v?{Tool.EscapeRegex(version)}(?:\s|$|（|\()");
        var start = Array.FindIndex(lines, line => heading.IsMatch(line));
        if (start < 0)
        {
            Console.Error.WriteLine($"CHANGELOG.md 未找到版本 {version} 的节（期望标题形如 \"## v{version}\"）");
            return Tool.Fail;
        }

        var end = start + 1;
        while (end < lines.Length && !Regex.IsMatch(lines[end], @"^##\s"))
        {
            end++;
        }

        var body = string.Join("\n", lines[start..end].Skip(1)).Trim();
        if (body.Length == 0)
        {
            Console.Error.WriteLine($"版本 {version} 的节为空：发布说明必须有内容");
            return Tool.Fail;
        }

        if (!Regex.IsMatch(body, @"^###\s", RegexOptions.Multiline))
        {
            Console.Error.WriteLine($"版本 {version} 的节缺少 \"### 新功能 / 优化 / 问题修复\" 三节结构");
            return Tool.Fail;
        }

        if (output is not null)
        {
            Tool.WriteText(output, body + "\n");
            Console.WriteLine($"已写出 {output}（{Encoding.UTF8.GetByteCount(body)} 字节）");
        }

        if (check)
        {
            Console.WriteLine($"CHANGELOG 版本节校验通过：v{version}（{body.Split('\n').Length} 行）");
        }

        return Tool.Ok;
    }
}
