// 发布打包入口（docs/release-process.md 4.2）：干净检查、全量门禁、重建、打包、产物校验、哈希。
// 不做提交、不打 tag、不上传；这些动作按发布流程逐项授权。
// 用法：
//   dotnet tools/scripts/release.cs                    版本取 Directory.Build.props，全量门禁
//   dotnet tools/scripts/release.cs --version 0.2.0    显式指定目标版本（须与 props 一致）
//   dotnet tools/scripts/release.cs --skip-verify      仅干跑打包链路，产物不得用于发布
using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

internal static class Release
{
    public static int Run(string[] args)
    {
        var version = "";
        var skipVerify = false;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--version":
                    if (i + 1 >= args.Length)
                    {
                        Console.Error.WriteLine("--version 缺少参数");
                        return Tool.Usage;
                    }

                    version = args[++i];
                    break;
                case "--skip-verify":
                    skipVerify = true;
                    break;
                default:
                    Console.Error.WriteLine($"未知参数：{args[i]}");
                    return Tool.Usage;
            }
        }

        var props = Tool.ReadText("Directory.Build.props");
        var propsMatch = Regex.Match(props, "<Version>([^<]+)</Version>");
        if (!propsMatch.Success)
        {
            Console.Error.WriteLine("无法从 Directory.Build.props 读取 Version");
            return Tool.Fail;
        }

        var propsVersion = propsMatch.Groups[1].Value;
        if (version.Length == 0)
        {
            version = propsVersion;
        }

        if (version != propsVersion)
        {
            Console.Error.WriteLine($"版本不一致：参数 {version}，Directory.Build.props 为 {propsVersion}。先改版本号再发布。");
            return Tool.Fail;
        }

        var outDir = $"artifacts/v{version}";
        Console.WriteLine($"目标版本：{version}");
        Console.WriteLine($"产物目录：{outDir}");

        // 1) 工作树必须干净
        var (statusCode, statusOut, _) = Tool.Run("git", ["status", "--porcelain"]);
        if (statusCode != 0 || statusOut.Trim().Length > 0)
        {
            Console.Error.WriteLine("工作树不干净，先提交或还原：");
            var (_, shortOut, _) = Tool.Run("git", ["status", "--short"]);
            Console.Error.Write(shortOut);
            return Tool.Fail;
        }

        // 2) tag 不得已存在
        var (tagCode, _, _) = Tool.Run("git", ["rev-parse", "-q", "--verify", $"refs/tags/v{version}"]);
        if (tagCode == 0)
        {
            Console.Error.WriteLine($"tag v{version} 已存在；已发布版本只增不改，改版本号后重走流程。");
            return Tool.Fail;
        }

        // 3) 全量门禁
        if (!skipVerify)
        {
            Console.WriteLine();
            Console.WriteLine("== 全量门禁（dotnet tools/scripts/verify.cs）==");
            var (verifyCode, verifyOut, verifyErr) = Tool.Run("dotnet", ["tools/scripts/verify.cs"]);
            Console.Write(verifyOut);
            Console.Error.Write(verifyErr);
            if (verifyCode != 0)
            {
                Console.Error.WriteLine("verify 未通过，停止发布。");
                return Tool.Fail;
            }
        }
        else
        {
            Console.WriteLine("警告：跳过 verify，产物仅供干跑，不得用于发布。");
        }

        // 4) 冻结清单与包面
        Console.WriteLine();
        Console.WriteLine("== 冻结清单 ==");
        var (freezeCode, freezeOut, freezeErr) = Tool.Run("dotnet", ["tools/scripts/freeze-check.cs", "--check"]);
        Console.Write(freezeOut);
        Console.Error.Write(freezeErr);
        if (freezeCode != 0)
        {
            Console.Error.WriteLine("冻结清单不匹配；改过冻结文件需 --write 重生成并提交。");
            return Tool.Fail;
        }

        Console.WriteLine();
        Console.WriteLine("== 包面门禁 ==");
        var (packCode, packOut, packErr) = Tool.Run("dotnet", ["tools/scripts/pack-check.cs", "--check"]);
        Console.Write(packOut);
        Console.Error.Write(packErr);
        if (packCode != 0)
        {
            Console.Error.WriteLine("包面不符（入口包或 dll 清单变化）。");
            return Tool.Fail;
        }

        // 5) 产物目录只允许空目录或不存在，避免覆盖历史产物
        if (Directory.Exists(outDir) && Directory.EnumerateFileSystemEntries(outDir).Any())
        {
            Console.Error.WriteLine($"{outDir} 已存在且有内容；不覆盖。确认后手工移走旧产物。");
            return Tool.Fail;
        }

        Directory.CreateDirectory(outDir);

        // 6) 强制全量重建：obj 残留的旧 nuspec 会把 repository commit 写成旧提交
        Console.WriteLine();
        Console.WriteLine("== 全量重建（--no-incremental）==");
        var (buildCode, buildOut, buildErr) = Tool.Run("dotnet", ["build", "-c", "Release", "--no-incremental"]);
        Console.Write(buildOut);
        Console.Error.Write(buildErr);
        if (buildCode != 0)
        {
            Console.Error.WriteLine("重建失败。");
            return Tool.Fail;
        }

        // 7) 打包
        Console.WriteLine();
        Console.WriteLine("== 打包 ==");
        var (nupkgCode, nupkgOut, nupkgErr) = Tool.Run("dotnet", ["pack", "-c", "Release", "--no-build", "-o", outDir]);
        Console.Write(nupkgOut);
        Console.Error.Write(nupkgErr);
        if (nupkgCode != 0)
        {
            Console.Error.WriteLine("dotnet pack 失败。");
            return Tool.Fail;
        }

        // 8) 产物校验（版本、包内文件、repository commit）
        Console.WriteLine();
        Console.WriteLine("== 产物校验 ==");
        var (verifyPkgCode, verifyPkgOut, verifyPkgErr) = Tool.Run("dotnet", ["tools/scripts/package-verify.cs", "--dir", outDir, "--version", version]);
        Console.Write(verifyPkgOut);
        Console.Error.Write(verifyPkgErr);
        if (verifyPkgCode != 0)
        {
            Console.Error.WriteLine("产物校验失败。");
            return Tool.Fail;
        }

        // 9) 哈希
        Console.WriteLine();
        Console.WriteLine("== 生成 SHA256SUMS ==");
        var packages = Directory.EnumerateFiles(outDir, "*.nupkg")
            .Select(Path.GetFileName)
            .OfType<string>()
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();
        var sums = new List<string>();
        foreach (var package in packages)
        {
            var hash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(outDir, package))));
            sums.Add($"{hash}  {package}");
        }

        var sumsText = string.Join('\n', sums);
        Tool.WriteText(Path.Combine(outDir, "SHA256SUMS"), sumsText + "\n");
        Console.WriteLine(sumsText);

        Console.WriteLine();
        Console.WriteLine("================ 发布产物就绪 ================");
        foreach (var entry in Directory.EnumerateFileSystemEntries(outDir)
            .Select(Path.GetFileName)
            .OfType<string>()
            .OrderBy(name => name, StringComparer.Ordinal))
        {
            Console.WriteLine(entry);
        }

        Console.WriteLine("----------------------------------------------");
        Console.WriteLine("后续动作需逐项授权（docs/release-process.md 4.3-4.4）：");
        Console.WriteLine($"  git tag -a v{version} -m \"v{version}\"");
        Console.WriteLine("  git push origin main --follow-tags");
        Console.WriteLine($"  dotnet nuget push {outDir}/ImgCs.Abstractions.{version}.nupkg --source https://api.nuget.org/v3/index.json");
        Console.WriteLine($"  dotnet nuget push {outDir}/ImgCs.Imaging.{version}.nupkg --source https://api.nuget.org/v3/index.json");
        Console.WriteLine($"  dotnet nuget push {outDir}/ImgCs.{version}.nupkg --source https://api.nuget.org/v3/index.json");
        Console.WriteLine($"  gh release create v{version} --notes-file docs/releases/v{version}.md {outDir}/*");
        return Tool.Ok;
    }
}
