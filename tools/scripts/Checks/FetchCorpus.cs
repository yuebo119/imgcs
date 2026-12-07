// 外部测试图片获取脚本（登记载体：docs/corpus-registry.md 第二节）
// 语料不随仓库分发（.gitignore 内）：本脚本下载到 tests/testdata/，供本地测试与基准使用。
// 数据集许可均明确允许任意目的使用与再分发（GB82/GB82-SC 为 CC0-1.0，PngSuite 为 van Schaik 免费许可）
// 净室边界：codec-corpus 只稀疏 checkout 图片目录，不取任何源码目录（NR-01/CR-02）
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

internal static class FetchCorpus
{
    public static int Run(string[] args)
    {
        var work = Path.Combine(Path.GetTempPath(), $"imgcs-fetch-corpus-{Environment.ProcessId.ToString(CultureInfo.InvariantCulture)}");
        Directory.CreateDirectory(work);
        try
        {
            FetchGb82(work);
            FetchPngSuite(work);
            Verify();
            Console.WriteLine("完成。语料在 tests/testdata/（.gitignore 内，不入库）；登记表：docs/corpus-registry.md 第二节");
            return Tool.Ok;
        }
        catch (Exception error) when (error is IOException or HttpRequestException or InvalidOperationException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"获取失败：{error.Message}");
            return Tool.Fail;
        }
        finally
        {
            // git clone 的对象文件只读，Windows 上递归删除可能抛 UnauthorizedAccessException；
            // 临时目录清理失败不影响已完成的下载与校验结果。
            try
            {
                Directory.Delete(work, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private static void FetchGb82(string work)
    {
        Console.WriteLine("[1/3] GB82 + GB82-SC（codec-corpus 子集，CC0，下载到 tests/testdata/png/<来源>）");
        if (File.Exists("tests/testdata/png/gb82/manifest.json") && File.Exists("tests/testdata/png/gb82-sc/manifest.json"))
        {
            Console.WriteLine("  已存在，跳过（重新获取请先删除 tests/testdata/png/gb82 与 gb82-sc）");
            return;
        }

        var repo = Path.Combine(work, "codec-corpus");
        var (cloneCode, _, cloneErr) = Tool.Run(
            "git",
            ["clone", "--depth", "1", "--filter=blob:none", "--sparse", "https://github.com/imazen/codec-corpus.git", repo],
            Tool.RepoRoot,
            300_000);
        if (cloneCode != 0)
        {
            throw new InvalidOperationException($"git clone 失败：{cloneErr.Trim()}");
        }

        var (sparseCode, _, sparseErr) = Tool.Run("git", ["sparse-checkout", "set", "gb82", "gb82-sc"], repo, 300_000);
        if (sparseCode != 0)
        {
            throw new InvalidOperationException($"git sparse-checkout 失败：{sparseErr.Trim()}");
        }

        foreach (var set in new[] { "gb82", "gb82-sc" })
        {
            var target = Path.Combine("tests/testdata/png", set);
            Directory.CreateDirectory(target);
            foreach (var png in Directory.EnumerateFiles(Path.Combine(repo, set), "*.png"))
            {
                File.Copy(png, Path.Combine(target, Path.GetFileName(png)), overwrite: true);
            }

            var license = Path.Combine(repo, set, "LICENSE");
            if (File.Exists(license))
            {
                File.Copy(license, Path.Combine(target, "LICENSE"), overwrite: true);
            }

            var manifest = new StringBuilder();
            manifest.Append("{\n");
            manifest.Append($"  \"dataset\": \"{set}\",\n");
            manifest.Append("  \"source\": \"https://github.com/imazen/codec-corpus （稀疏 checkout，仅图片目录）\",\n");
            manifest.Append("  \"license\": \"CC0-1.0 Universal（原文见本目录 LICENSE）\",\n");
            manifest.Append($"  \"retrieved\": \"{DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}\",\n");
            manifest.Append("  \"files\": [\n");
            var files = Directory.EnumerateFiles(target, "*.png")
                .Select(path => Path.GetFileName(path))
                .OfType<string>()
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToList();
            for (var i = 0; i < files.Count; i++)
            {
                var name = files[i];
                var path = Path.Combine(target, name);
                var bytes = new FileInfo(path).Length;
                var hash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
                manifest.Append($"    {{\"file\": \"{name}\", \"bytes\": {bytes.ToString(CultureInfo.InvariantCulture)}, \"sha256\": \"{hash}\"}}");
                manifest.Append(i == files.Count - 1 ? "\n" : ",\n");
            }

            manifest.Append("  ]\n");
            manifest.Append("}\n");
            Tool.WriteText(Path.Combine(target, "manifest.json"), manifest.ToString());
            Console.WriteLine($"  {set}：{files.Count} 张 + manifest.json");
        }
    }

    private static void FetchPngSuite(string work)
    {
        Console.WriteLine("[2/3] PngSuite（van Schaik 许可，下载到 tests/testdata/png/pngsuite）");
        if (File.Exists("tests/testdata/png/pngsuite/manifest.txt"))
        {
            Console.WriteLine("  已存在，跳过（重新获取请先删除 tests/testdata/png/pngsuite）");
            return;
        }

        var zipPath = Path.Combine(work, "PngSuite.zip");
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
        var bytes = client.GetByteArrayAsync("http://www.schaik.com/pngsuite/PngSuite-2017jul19.zip").GetAwaiter().GetResult();
        File.WriteAllBytes(zipPath, bytes);

        var target = "tests/testdata/png/pngsuite";
        Directory.CreateDirectory(target);
        ZipFile.ExtractToDirectory(zipPath, target, overwriteFiles: true);

        // 逐文件哈希清单（sha256sum -c 可直接核对）
        var lines = new List<string>();
        foreach (var png in Directory.EnumerateFiles(target, "*.png").Select(path => Path.GetFileName(path)).OfType<string>().OrderBy(name => name, StringComparer.Ordinal))
        {
            var hash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(target, png))));
            lines.Add($"{hash}  {png}");
        }

        Tool.WriteText(Path.Combine(target, "manifest.txt"), string.Join('\n', lines) + "\n");
        Console.WriteLine($"  PngSuite：{lines.Count} 张 + manifest.txt");
    }

    private static void Verify()
    {
        Console.WriteLine("[3/3] 校验");
        var target = "tests/testdata/png/pngsuite";
        var manifestPath = Path.Combine(target, "manifest.txt");
        var mismatched = new List<string>();
        foreach (var rawLine in Tool.ReadText(manifestPath).Replace("\r\n", "\n").Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            if (line.Length == 0)
            {
                continue;
            }

            var parts = line.Split("  ", 2);
            if (parts.Length != 2)
            {
                continue;
            }

            var path = Path.Combine(target, parts[1]);
            var actual = File.Exists(path) ? Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path))) : "";
            if (actual != parts[0])
            {
                mismatched.Add(parts[1]);
            }
        }

        if (mismatched.Count > 0)
        {
            throw new InvalidOperationException($"PngSuite 哈希核对失败：{string.Join(", ", mismatched)}");
        }

        Console.WriteLine("  PngSuite 哈希核对通过");
        foreach (var set in new[] { "gb82", "gb82-sc" })
        {
            var count = Directory.EnumerateFiles(Path.Combine("tests/testdata/png", set), "*.png").Count();
            Console.WriteLine($"  {set}：{count} 张（gb82 应为 25，gb82-sc 应为 10）");
        }
    }
}
