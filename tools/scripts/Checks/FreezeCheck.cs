// 冻结清单校验（ADR-027 §6，F-5）：关键契约文件的哈希清单，发布时启用。
// 用法：
//   dotnet tools/scripts/freeze-check.cs --write   生成 tools/freeze-manifest.json
//   dotnet tools/scripts/freeze-check.cs --check   比对（任一文件缺失或内容变化即 exit 1）
// 清单故意只覆盖「发布契约」文件：PublicAPI、ADR-027、架构文档、门禁基线。
// 改这些文件必须显式重生成清单并单独提交，形成发布前的审计 trail。
using System.Text.Json.Nodes;

internal static class FreezeCheck
{
    public const string ManifestPath = "tools/freeze-manifest.json";

    private static readonly string[] Files =
    [
        "README.md",
        "docs/architecture.md",
        "docs/format-scope.md",
        "docs/decisions/ADR-027-architecture-freeze.md",
        "perf-thresholds.md",
        "perf-budgets.md",
        "src/ImgCs.Abstractions/PublicAPI.Shipped.txt",
        "src/ImgCs.Abstractions/PublicAPI.Unshipped.txt",
        "src/ImgCs/PublicAPI.Shipped.txt",
        "src/ImgCs/PublicAPI.Unshipped.txt",
        "src/ImgCs.Imaging/PublicAPI.Shipped.txt",
        "src/ImgCs.Imaging/PublicAPI.Unshipped.txt",
        "tools/api-surface-baseline.json",
        "tools/arch-invariants-baseline.json",
        "tools/public-struct-baseline.json",
    ];

    public static int Run(string[] args)
    {
        var write = args.Contains("--write");
        var check = args.Contains("--check");

        if (write)
        {
            var entries = new JsonObject();
            foreach (var file in Files)
            {
                if (!File.Exists(file))
                {
                    Console.Error.WriteLine($"缺少关键文件：{file}");
                    return Tool.Fail;
                }

                entries[file] = Tool.Sha256Hex(Tool.ReadText(file));
            }

            var manifest = new JsonObject
            {
                ["_readme"] = "发布契约文件哈希清单（ADR-027 §6）。改文件必须显式重生成。",
                ["files"] = entries,
            };
            Tool.WriteText(ManifestPath, Tool.ToJson(manifest) + "\n");
            Console.WriteLine($"已写入 {ManifestPath}（{Files.Length} 个文件）");
            return Tool.Ok;
        }

        if (!check)
        {
            Console.Error.WriteLine("用法：dotnet tools/scripts/freeze-check.cs --write | --check");
            return Tool.Usage;
        }

        if (!File.Exists(ManifestPath))
        {
            Console.Error.WriteLine($"缺少 {ManifestPath}，先运行 --write");
            return Tool.Fail;
        }

        var manifestText = Tool.ReadText(ManifestPath);
        var root = JsonNode.Parse(manifestText.TrimStart('\uFEFF'));
        var problems = new List<string>();
        if (root?["files"] is not JsonObject recorded)
        {
            Console.Error.WriteLine("freeze-check: FAIL（清单缺少 files 对象）");
            return Tool.Fail;
        }

        foreach (var (file, expectedNode) in recorded)
        {
            var expected = expectedNode?.GetValue<string>() ?? "";
            if (!File.Exists(file))
            {
                problems.Add($"关键文件缺失：{file}");
                continue;
            }

            if (Tool.Sha256Hex(Tool.ReadText(file)) != expected)
            {
                problems.Add($"关键文件已变更：{file}");
            }
        }

        if (problems.Count > 0)
        {
            Console.Error.WriteLine("freeze-check: FAIL");
            foreach (var problem in problems)
            {
                Console.Error.WriteLine($"  {problem}");
            }

            Console.Error.WriteLine("如为合法变更，重跑 dotnet tools/scripts/freeze-check.cs --write 并单独提交清单。");
            return Tool.Fail;
        }

        Console.WriteLine($"freeze-check: PASS（{recorded.Count} 个关键文件一致）");
        return Tool.Ok;
    }
}
