// 对照实现包按需下载脚本（CR-07：对照黑盒基础设施）。
// 两个对照包不写在工程文件与 CPM 中（不随源码上传包引用与版本），由本脚本在构建前
// 从 api.nuget.org 下载 nupkg 到 .refs/nupkgs/（.gitignore 内，不入库），并生成
// .refs/refs.props 供根 Directory.Build.targets 在还原阶段动态注入 PackageReference。
// 版本锁定在本脚本常量，是两包版本的单一事实源；工程文件与 CPM 不再声明它们。
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

internal static class FetchRefs
{
    // 版本锁定：与历史判定批的对照口径一致（ADR-004 后果要求版本可追溯）。
    // Id 为 NuGet 包 ID 规范形式；UrlId 为 flatcontainer 路径用的小写形式。
    private static readonly (string Id, string UrlId, string Version)[] Packages =
    [
        ("SixLabors.ImageSharp", "sixlabors.imagesharp", "3.1.12"),
        ("Sdcb.SimdCodecs", "sdcb.simdcodecs", "2.1.0"),
    ];

    private const string RefsDir = ".refs";
    private const string NupkgsDir = ".refs/nupkgs";
    private const string ManifestPath = ".refs/manifest.json";
    private const string RefsPropsPath = ".refs/refs.props";

    public static int Run(string[] args)
    {
        try
        {
            Directory.CreateDirectory(NupkgsDir);
            var entries = new List<string>();
            foreach (var (id, urlId, version) in Packages)
            {
                entries.Add(Fetch(id, urlId, version));
            }

            WriteManifest(entries);
            WriteRefsProps();
            Console.WriteLine($"完成。对照包在 {NupkgsDir}/（.gitignore 内，不入库）；引用注入清单：{RefsPropsPath}");
            return Tool.Ok;
        }
        catch (Exception error) when (error is IOException or HttpRequestException or InvalidOperationException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"获取失败：{error.Message}");
            return Tool.Fail;
        }
    }

    private static string Fetch(string id, string urlId, string version)
    {
        var fileName = $"{urlId}.{version}.nupkg";
        var target = Path.Combine(NupkgsDir, fileName);
        var url = $"https://api.nuget.org/v3-flatcontainer/{urlId}/{version}/{fileName}";
        Console.WriteLine($"[下载] {id} {version}");

        if (File.Exists(target))
        {
            var existing = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(target)));
            Console.WriteLine($"  已存在，跳过（重新获取请先删除 {target}）");
            return $"{{\"id\": \"{id}\", \"version\": \"{version}\", \"nupkg\": \"{fileName}\", \"sha256\": \"{existing}\"}}";
        }

        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
        var bytes = client.GetByteArrayAsync(url).GetAwaiter().GetResult();
        File.WriteAllBytes(target, bytes);
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        Console.WriteLine($"  已下载 {bytes.Length} 字节，SHA-256 {hash}");
        return $"{{\"id\": \"{id}\", \"version\": \"{version}\", \"nupkg\": \"{fileName}\", \"sha256\": \"{hash}\"}}";
    }

    private static void WriteManifest(List<string> entries)
    {
        var text = "{\n  \"packages\": [\n";
        for (var i = 0; i < entries.Count; i++)
        {
            text += "    " + entries[i];
            text += i == entries.Count - 1 ? "\n" : ",\n";
        }

        text += "  ]\n}\n";
        Tool.WriteText(ManifestPath, text);
    }

    private static void WriteRefsProps()
    {
        var sb = new StringBuilder();
        sb.Append("<Project>\n");
        sb.Append("  <!-- 由 tools/scripts/fetch-refs.cs 生成，勿手工编辑；版本锁定见该脚本常量。 -->\n");
        sb.Append("  <ItemGroup Condition=\"'$(ReferenceGroup)' != ''\">\n");
        foreach (var (id, _, version) in Packages)
        {
            sb.Append($"    <PackageVersion Include=\"{id}\" Version=\"{version}\" />\n");
        }

        sb.Append("  </ItemGroup>\n");
        sb.Append("  <ItemGroup Condition=\"'$(ReferenceGroup)' != ''\">\n");
        foreach (var (id, _, _) in Packages)
        {
            sb.Append($"    <PackageReference Include=\"{id}\" Source=\"$(MSBuildThisFileDirectory)nupkgs\" />\n");
        }

        sb.Append("  </ItemGroup>\n");
        sb.Append("</Project>\n");
        Tool.WriteText(RefsPropsPath, sb.ToString());
    }
}
