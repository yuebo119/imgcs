// 包面门禁（任务 O-23 / 审计 A-1 / F-4）：dotnet pack 只能产出三个入口包，
// 且每个包 lib/net11.0 下的 dll 清单必须精确（两包不得含同名程序集）。
// 用法：
//   dotnet tools/scripts/pack-check.cs            报告模式（打印包与 dll 清单）
//   dotnet tools/scripts/pack-check.cs --check    门禁模式（集合或清单不符 exit 1）
// 前置：Release 构建产物已存在（verify 第 1 步先构建，故这里用 --no-build）。
using System.IO.Compression;
using System.Text.RegularExpressions;

internal static class PackCheck
{
    private static readonly string[] Expected = ["ImgCs", "ImgCs.Abstractions", "ImgCs.Imaging"];

    public static int Run(string[] args)
    {
        var checkOnly = args.Contains("--check");
        var outDir = Directory.CreateTempSubdirectory("imgcs-pack-check-").FullName;
        try
        {
            var (code, stdout, stderr) = Tool.Run("dotnet", ["pack", "-c", "Release", "--no-build", "-o", outDir]);
            if (code != 0)
            {
                Console.Error.WriteLine("pack-check：dotnet pack 失败");
                Console.Error.Write(stdout + stderr);
                return Tool.Fail;
            }

            var packages = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var path in Directory.EnumerateFiles(outDir, "*.nupkg"))
            {
                packages[PackageIdFromFileName(Path.GetFileName(path))] = path;
            }

            var actual = packages.Keys.OrderBy(name => name, StringComparer.Ordinal).ToList();
            var expected = Expected.OrderBy(name => name, StringComparer.Ordinal).ToList();
            var problems = new List<string>();

            var missing = expected.Where(id => !actual.Contains(id, StringComparer.Ordinal)).ToList();
            var extra = actual.Where(id => !expected.Contains(id, StringComparer.Ordinal)).ToList();
            if (missing.Count > 0)
            {
                problems.Add($"缺少包：{string.Join(", ", missing)}");
            }

            if (extra.Count > 0)
            {
                problems.Add($"多余包：{string.Join(", ", extra)}（内部项目不应可打包）");
            }

            if (problems.Count == 0)
            {
                var codecs = CodecAssemblies();
                var facadeDlls = ListPackageDlls(packages["ImgCs"]);
                var abstractionsDlls = ListPackageDlls(packages["ImgCs.Abstractions"]);
                var imagingDlls = ListPackageDlls(packages["ImgCs.Imaging"]);

                if (!checkOnly)
                {
                    Console.WriteLine($"ImgCs lib: {(facadeDlls.Count > 0 ? string.Join(", ", facadeDlls) : "（空）")}");
                    Console.WriteLine($"ImgCs.Abstractions lib: {(abstractionsDlls.Count > 0 ? string.Join(", ", abstractionsDlls) : "（空）")}");
                    Console.WriteLine($"ImgCs.Imaging lib: {(imagingDlls.Count > 0 ? string.Join(", ", imagingDlls) : "（空）")}");
                }

                // 入口包把内部实现一起投递：门面 + Core + 全部 Codecs。
                var expectedFacade = new List<string> { "ImgCs.dll", "ImgCs.Core.dll" };
                expectedFacade.AddRange(codecs.Select(name => $"{name}.dll"));
                expectedFacade.Sort(StringComparer.Ordinal);
                var facadeSet = facadeDlls.ToHashSet(StringComparer.Ordinal);
                foreach (var dll in expectedFacade)
                {
                    if (!facadeSet.Contains(dll))
                    {
                        problems.Add($"ImgCs 包缺少 {dll}");
                    }
                }

                foreach (var dll in facadeDlls)
                {
                    if (!expectedFacade.Contains(dll, StringComparer.Ordinal))
                    {
                        problems.Add($"ImgCs 包含多余程序集：{dll}");
                    }
                }

                // Abstractions 与 Imaging 各自只投递自己的程序集。
                if (string.Join(",", abstractionsDlls) != "ImgCs.Abstractions.dll")
                {
                    problems.Add($"ImgCs.Abstractions 包内容不符：{(abstractionsDlls.Count > 0 ? string.Join(", ", abstractionsDlls) : "（空）")}");
                }

                if (string.Join(",", imagingDlls) != "ImgCs.Imaging.dll")
                {
                    problems.Add($"ImgCs.Imaging 包内容不符：{(imagingDlls.Count > 0 ? string.Join(", ", imagingDlls) : "（空）")}");
                }

                // 两包不得含同名程序集（A-1：曾出现两个包各带一份 ImgCs.Primitives.dll）。
                var shared = facadeDlls.Where(dll => imagingDlls.Contains(dll, StringComparer.Ordinal)).ToList();
                if (shared.Count > 0)
                {
                    problems.Add($"两个入口包含同名程序集：{string.Join(", ", shared)}");
                }

                if (facadeDlls.Any(dll => dll.Contains("Primitives", StringComparison.Ordinal)))
                {
                    problems.Add("入口包含 ImgCs.Primitives.dll（程序集已合并进 Abstractions）");
                }
            }

            if (problems.Count > 0)
            {
                foreach (var problem in problems)
                {
                    Console.Error.WriteLine($"包面违规：{problem}");
                }

                return Tool.Fail;
            }

            Console.WriteLine($"包面通过（恰好 {actual.Count} 个：{string.Join(", ", actual)}；三包 dll 清单精确，无同名程序集）");
            return Tool.Ok;
        }
        finally
        {
            try
            {
                Directory.Delete(outDir, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    // 包文件名形如 ImgCs.1.0.0.nupkg 或 ImgCs.1.0.0-test1.nupkg；包 ID 是去掉版本后缀。
    private static string PackageIdFromFileName(string fileName)
    {
        var stem = fileName[..^".nupkg".Length];
        return Regex.Replace(stem, @"\.[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z.-]+)?$", "");
    }

    /** 读取 nupkg 的 lib/net11.0 下的 dll 文件名（nupkg 是标准 zip）。 */
    private static List<string> ListPackageDlls(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        var dlls = new List<string>();
        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            if (name.StartsWith("lib/net11.0/", StringComparison.OrdinalIgnoreCase)
                && name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            {
                dlls.Add(name[(name.LastIndexOf('/') + 1)..]);
            }
        }

        dlls.Sort(StringComparer.Ordinal);
        return dlls;
    }

    private static List<string> CodecAssemblies() =>
        Directory.EnumerateDirectories("src")
            .Select(Path.GetFileName)
            .OfType<string>()
            .Where(name => name.StartsWith("ImgCs.Codecs.", StringComparison.Ordinal))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();
}
