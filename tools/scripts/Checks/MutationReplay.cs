// 变异回放（任务 O-24）：源码级变异 + 跑测试 + 判 killed/survived + 自动恢复。
//
// 为什么不用 Stryker.NET：5.0.0 不支持 Microsoft.Testing.Platform（stryker-net#3094），
// 本仓测试项目是 xunit v3 + MTP。切到 VSTest 形态后变异体可以执行，但实测 172 个
// 变异体全部 Survived、测试发现数远少于实际（Abstractions 报 906 但 0 killed，
// Qoi 报 12 项却 375 个变异体全存活），属工具与 .NET 11 的兼容缺陷，不是配置可修。
//
// 本脚本做的是最小可信版本：按清单对指定源码做单点替换，跑一遍测试，看是否变红。
// 变红 = killed（测试有效）；仍绿 = survived（测试缺口）。每个变异体都恢复原文件，
// 恢复失败立即退出（不留脏工作树）。
//
// 用法：
//   dotnet tools/scripts/mutation-replay.cs                 跑全部清单
//   dotnet tools/scripts/mutation-replay.cs --list          只列出清单
//   dotnet tools/scripts/mutation-replay.cs --only <id>     只跑一个
//   dotnet tools/scripts/mutation-replay.cs --json          机器可读输出
//
// 退出码：0 全部 killed / 1 存在 survived / 2 用法或清单错误 / 3 恢复失败（工作树需人工检查）。
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

internal static class MutationReplay
{
    private const string DefaultManifest = "tools/mutation-replay.json";
    private const string TestsProject = "tests/ImgCs.Tests/ImgCs.Tests.csproj";

    private sealed record Options(bool List, string? Only, bool Json, string? Manifest);

    private sealed record Entry(string Id, string File, string Find, string Replace, string Reason, string? TestFilter);

    public static int Run(string[] args)
    {
        Options options;
        try
        {
            options = ParseArgs(args);
        }
        catch (ArgumentException error)
        {
            Console.Error.WriteLine(error.Message);
            Usage();
            return Tool.Usage;
        }

        var manifestPath = options.Manifest ?? DefaultManifest;
        var entries = LoadManifest(manifestPath);
        if (entries is null)
        {
            return Tool.Usage;
        }

        var selected = options.Only is null ? entries : entries.Where(entry => entry.Id == options.Only).ToList();
        if (options.Only is not null && selected.Count == 0)
        {
            Console.Error.WriteLine($"清单里没有 id={options.Only}");
            return Tool.Usage;
        }

        if (options.List)
        {
            foreach (var entry in selected)
            {
                Console.WriteLine($"{entry.Id}\t{entry.File}\t{entry.Reason}");
            }

            return Tool.Ok;
        }

        // 基线必须绿：基线就红的话，killed 无从判定。
        var baselineStatus = RunTests(null);
        if (baselineStatus != "pass")
        {
            Console.Error.WriteLine($"基线测试未通过（{baselineStatus}），无法判定变异体是否被杀。先修测试。");
            return Tool.Usage;
        }

        var results = new List<(string Id, string File, string Reason, string Status, string Detail)>();
        foreach (var entry in selected)
        {
            var applied = ApplyMutation(entry);
            if (applied is null)
            {
                return Tool.Usage;
            }

            var status = string.Empty;
            try
            {
                status = RunTests(entry.TestFilter);
            }
            finally
            {
                if (!Restore(applied.Value.Path, applied.Value.Original))
                {
                    Console.Error.WriteLine($"恢复失败：{entry.File}（工作树需人工检查）");
                    Environment.Exit(3);
                }
            }

            // 变异后仍绿 = survived（测试没抓住）；测试失败 = killed；
            // 编译失败或超时 = invalid：变异体没能进入测试执行，不能算 killed（G-4）。
            var outcome = status switch
            {
                "pass" => "survived",
                "test-failed" => "killed",
                _ => "invalid",
            };
            results.Add((entry.Id, entry.File, entry.Reason, outcome, status));
            if (!options.Json)
            {
                var label = outcome switch
                {
                    "survived" => "SURVIVED",
                    "killed" => "KILLED  ",
                    _ => "INVALID ",
                };
                Console.WriteLine($"{label}  {entry.Id}  {entry.Reason}{(outcome == "invalid" ? $"（{status}）" : "")}");
            }
        }

        // 恢复源码后重建测试产物：否则下一次 --no-build 跑到的还是变异体编出的 DLL（产物新鲜度）。
        var (buildCode, buildOut, buildErr) = Tool.Run("dotnet", ["build", TestsProject, "-c", "Release", "--nologo"], Tool.RepoRoot, 300_000);
        if (buildCode != 0)
        {
            Console.Error.WriteLine($"警告：变异回放结束后重建失败，后续测试请先手动 build。\n{buildOut}{buildErr}");
        }

        if (options.Json)
        {
            var array = new JsonArray();
            foreach (var (id, file, reason, status, detail) in results)
            {
                array.Add(new JsonObject
                {
                    ["id"] = id,
                    ["file"] = file,
                    ["reason"] = reason,
                    ["status"] = status,
                    ["detail"] = detail,
                });
            }

            var jsonOptions = new System.Text.Json.JsonSerializerOptions
            {
                WriteIndented = true,
                IndentSize = 2,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            };
            Console.WriteLine(array.ToJsonString(jsonOptions).Replace("\r\n", "\n"));
        }
        else
        {
            var killed = results.Count(result => result.Status == "killed");
            Console.WriteLine($"\n变异体 {results.Count} 个，killed {killed}，survived {results.Count - killed}");
        }

        return results.All(result => result.Status == "killed") ? Tool.Ok : Tool.Fail;
    }

    private static Options ParseArgs(string[] argv)
    {
        var list = false;
        string? only = null;
        var json = false;
        string? manifest = null;
        for (var i = 0; i < argv.Length; i++)
        {
            switch (argv[i])
            {
                case "--list":
                    list = true;
                    break;
                case "--only":
                    if (i + 1 >= argv.Length)
                    {
                        throw new ArgumentException("--only 缺少参数");
                    }

                    only = argv[++i];
                    break;
                case "--json":
                    json = true;
                    break;
                case "--manifest":
                    if (i + 1 >= argv.Length)
                    {
                        throw new ArgumentException("--manifest 缺少参数");
                    }

                    manifest = argv[++i];
                    break;
                case "--help":
                case "-h":
                    Usage();
                    Environment.Exit(Tool.Usage);
                    break;
                default:
                    throw new ArgumentException($"未知参数：{argv[i]}");
            }
        }

        return new Options(list, only, json, manifest);
    }

    private static void Usage() =>
        Console.Error.WriteLine(@"用法：
  dotnet tools/scripts/mutation-replay.cs [--list] [--only <id>] [--json] [--manifest <path>]

清单在 tools/mutation-replay.json：每条含 id、file、find、replace、reason、testFilter。
每个变异体跑完后文件自动恢复。");

    private static List<Entry>? LoadManifest(string path)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(Tool.ReadText(path).TrimStart('\uFEFF'));
        }
        catch (Exception error) when (error is IOException or InvalidOperationException)
        {
            Console.Error.WriteLine($"无法读取清单 {path}：{error.Message}");
            return null;
        }

        if (root is not JsonArray array || array.Count == 0)
        {
            Console.Error.WriteLine("清单为空或格式不是数组");
            return null;
        }

        var entries = new List<Entry>();
        foreach (var item in array)
        {
            if (item is null)
            {
                continue;
            }

            string? Get(string name) => item[name]?.GetValue<string>();
            var id = Get("id");
            var file = Get("file");
            var find = Get("find");
            var replace = Get("replace");
            var reason = Get("reason");
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(file) || find is null || replace is null || string.IsNullOrEmpty(reason))
            {
                Console.Error.WriteLine($"清单项缺字段：{item.ToJsonString()}");
                return null;
            }

            entries.Add(new Entry(id, file, find, replace, reason, Get("testFilter")));
        }

        return entries;
    }

    /**
     * 跑一次测试并分类结果（G-4）：pass / test-failed / compile-failed / timeout。
     * 只有 test-failed 才算 killed；编译失败与超时记 invalid，不能冒充「测试抓住了变异」。
     */
    private static string RunTests(string? testFilter)
    {
        var args = new List<string> { "test", TestsProject, "-c", "Release", "--nologo" };
        if (!string.IsNullOrEmpty(testFilter))
        {
            args.Add("--filter");
            args.Add(testFilter);
        }

        var (code, stdout, stderr) = Tool.Run("dotnet", args, Tool.RepoRoot, 600_000);
        if (code == 0)
        {
            return "pass";
        }

        if (code == -1)
        {
            return "timeout";
        }

        var output = stdout + stderr;
        return Regex.IsMatch(output, @"error CS\d+")
            || output.Contains("生成失败", StringComparison.Ordinal)
            || output.Contains("Build FAILED", StringComparison.Ordinal)
            ? "compile-failed"
            : "test-failed";
    }

    private static (string Path, string Original)? ApplyMutation(Entry entry)
    {
        var path = Path.Combine(Tool.RepoRoot, entry.File);
        var original = Tool.ReadText(path);
        var occurrences = original.Split(entry.Find).Length - 1;
        if (occurrences != 1)
        {
            Console.Error.WriteLine($"find 文本命中 {occurrences} 次（要求恰好 1 次）：{entry.File}");
            return null;
        }

        Tool.WriteText(path, original.Replace(entry.Find, entry.Replace, StringComparison.Ordinal));
        return (path, original);
    }

    private static bool Restore(string path, string original)
    {
        try
        {
            Tool.WriteText(path, original);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
