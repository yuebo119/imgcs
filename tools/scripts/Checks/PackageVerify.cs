// 发布产物校验：三个 nupkg 的版本、包内 README/许可文件、repository commit 与发布提交一致。
// 用法：
//   dotnet tools/scripts/package-verify.cs --dir artifacts/v0.1.0 --version 0.1.0
//   dotnet tools/scripts/package-verify.cs --dir artifacts/v0.1.0 --version 0.1.0 --commit <sha>
// 默认用当前 HEAD 作为期望提交；任一不符 exit 1。
// 动机：dotnet pack 会复用 obj 缓存，改文档后重打包可能仍指向旧提交（已实际发生一次）。
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

internal static class PackageVerify
{
    private static readonly string[] Expected = ["ImgCs", "ImgCs.Abstractions", "ImgCs.Imaging"];
    private static readonly string[] RequiredFiles = ["README.md", "LICENSE", "THIRD-PARTY-NOTICES.md"];

    public static int Run(string[] args)
    {
        string? Arg(string name)
        {
            var index = Array.IndexOf(args, name);
            return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
        }

        var dir = Arg("--dir");
        var version = Arg("--version");
        if (dir is null || version is null)
        {
            Console.Error.WriteLine("用法：dotnet tools/scripts/package-verify.cs --dir artifacts/vX.Y.Z --version X.Y.Z [--commit <sha>]");
            return Tool.Usage;
        }

        var expectedCommit = Arg("--commit");
        if (expectedCommit is null)
        {
            var (code, output, _) = Tool.Run("git", ["rev-parse", "HEAD"]);
            if (code != 0)
            {
                Console.Error.WriteLine("无法读取 HEAD 提交；用 --commit 显式指定");
                return Tool.Usage;
            }

            expectedCommit = output.Trim();
        }

        var packages = Directory.Exists(dir)
            ? Directory.EnumerateFiles(dir, "*.nupkg").Select(Path.GetFileName).OrderBy(name => name, StringComparer.Ordinal).ToList()
            : [];
        var failures = new List<string>();

        if (packages.Count != Expected.Length)
        {
            failures.Add($"包数量 {packages.Count}，期望 {Expected.Length}：{(packages.Count > 0 ? string.Join(", ", packages) : "（空）")}");
        }

        foreach (var id in Expected)
        {
            var file = $"{id}.{version}.nupkg";
            if (!packages.Contains(file, StringComparer.Ordinal))
            {
                failures.Add($"缺少 {file}");
                continue;
            }

            var entries = ReadZipEntries(Path.Combine(dir, file));
            var nuspecName = entries.Keys.FirstOrDefault(name => name.EndsWith(".nuspec", StringComparison.Ordinal));
            var nuspec = nuspecName is null ? "" : entries[nuspecName];
            if (nuspec.Length == 0)
            {
                failures.Add($"{file}：没有 nuspec");
                continue;
            }

            var idMatch = Regex.Match(nuspec, "<id>([^<]+)</id>");
            if (!idMatch.Success || idMatch.Groups[1].Value != id)
            {
                failures.Add($"{file}：包 ID 为 {(idMatch.Success ? idMatch.Groups[1].Value : "（缺失）")}，期望 {id}");
            }

            var versionMatch = Regex.Match(nuspec, "<version>([^<]+)</version>");
            if (!versionMatch.Success || versionMatch.Groups[1].Value != version)
            {
                failures.Add($"{file}：版本为 {(versionMatch.Success ? versionMatch.Groups[1].Value : "（缺失）")}，期望 {version}");
            }

            var commitMatch = Regex.Match(nuspec, @"<repository[^>]*\bcommit=""([0-9a-f]+)""");
            if (!commitMatch.Success)
            {
                failures.Add($"{file}：nuspec 缺少 repository commit");
            }
            else if (commitMatch.Groups[1].Value != expectedCommit)
            {
                failures.Add($"{file}：repository commit 为 {Short(commitMatch.Groups[1].Value)}，期望 {Short(expectedCommit)}（obj 缓存旧提交，需 --no-incremental 重建后重打包）");
            }

            foreach (var required in RequiredFiles)
            {
                if (!entries.ContainsKey(required))
                {
                    failures.Add($"{file}：包内缺少 {required}");
                }
            }

            if (!entries.Keys.Any(name => name.StartsWith("lib/net11.0/", StringComparison.Ordinal) && name.EndsWith(".dll", StringComparison.Ordinal)))
            {
                failures.Add($"{file}：lib/net11.0 下没有 dll");
            }
        }

        if (failures.Count > 0)
        {
            Console.Error.WriteLine("包产物校验失败：");
            foreach (var failure in failures)
            {
                Console.Error.WriteLine($"  - {failure}");
            }

            return Tool.Fail;
        }

        Console.WriteLine($"包产物校验通过：{packages.Count} 个包，版本 {version}，repository commit {Short(expectedCommit)}");
        return Tool.Ok;
    }

    private static string Short(string commit) => commit.Length > 8 ? commit[..8] : commit;

    /** 返回 entry 名 → 解压后文本（只覆盖 nupkg 用到的文本 entry；二进制 entry 解码为替换字符，不参与校验）。 */
    private static Dictionary<string, string> ReadZipEntries(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            using var stream = entry.Open();
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            entries[name] = Encoding.UTF8.GetString(memory.ToArray()).TrimStart('\uFEFF');
        }

        return entries;
    }
}
