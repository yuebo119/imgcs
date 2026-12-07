// AOT 链接环境探测（原 tools/aot-probe/env.sh 的 C# 等价实现）。
// 本机 VS 18 未注册到 vswhere、vcvars 脚本位置变更，因此直接探测 MSVC 与 Windows SDK 目录，
// 返回 publish 进程需要挂载的 PATH/INCLUDE/LIB。
// 实测要点：LIB 必须与 dotnet publish 在同一环境链（含 SDK 的 um/ucrt x64），否则 LNK1181。

internal static class AotEnvironment
{
    /** 探测 MSVC 与 Windows SDK 并返回 publish 需要的 PATH/INCLUDE/LIB（非 Windows 或未找到时返回 null）。 */
    public static Dictionary<string, string>? TryFindMsvcEnv(out string note)
    {
        note = "";
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        var vsRoot = @"C:\Program Files\Microsoft Visual Studio";
        string? msvcBin = null;
        if (Directory.Exists(vsRoot))
        {
            // 只接受确有 cl.exe 的目录（部分版本目录只含分析工具）；按版本路径倒序取最高。
            var candidates = new List<string>();
            foreach (var edition in Directory.EnumerateDirectories(vsRoot))
            {
                var toolsRoot = Path.Combine(edition, "Enterprise", "VC", "Tools", "MSVC");
                if (!Directory.Exists(toolsRoot))
                {
                    continue;
                }

                foreach (var version in Directory.EnumerateDirectories(toolsRoot))
                {
                    var bin = Path.Combine(version, "bin", "Hostx64", "x64");
                    if (File.Exists(Path.Combine(bin, "cl.exe")))
                    {
                        candidates.Add(bin);
                    }
                }
            }

            msvcBin = candidates.OrderByDescending(path => path, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
        }

        var kitsLib = @"C:\Program Files (x86)\Windows Kits\10\Lib";
        string? sdkVersion = null;
        if (Directory.Exists(kitsLib))
        {
            sdkVersion = Directory.EnumerateDirectories(kitsLib)
                .Select(Path.GetFileName)
                .OfType<string>()
                .OrderByDescending(name => name, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
        }

        if (msvcBin is null || sdkVersion is null)
        {
            Console.Error.WriteLine($"aot env: 未找到 MSVC 或 Windows SDK（MSVC_BIN={msvcBin ?? ""} SDK_VER={sdkVersion ?? ""}）");
            return null;
        }

        // msvcBin 形如 .../MSVC/<版本>/bin/Hostx64/x64；向上三级得到 .../MSVC/<版本>
        // （旧 env.sh 是去掉 /bin/Hostx64/x64 后缀，等价）。
        var msvcRoot = Path.GetFullPath(Path.Combine(msvcBin, "..", "..", ".."));
        var sdkLib = Path.Combine(kitsLib, sdkVersion);
        var sdkInclude = Path.Combine(@"C:\Program Files (x86)\Windows Kits\10\Include", sdkVersion);
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        var env = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["PATH"] = msvcBin + ";" + path,
            ["INCLUDE"] = Path.Combine(msvcRoot, "include") + $";{sdkInclude}\\ucrt;{sdkInclude}\\um;{sdkInclude}\\shared",
            ["LIB"] = Path.Combine(msvcRoot, "lib", "x64") + $";{sdkLib}\\ucrt\\x64;{sdkLib}\\um\\x64",
        };
        note = $"MSVC={msvcRoot} SDK={sdkVersion}（已导出 PATH/INCLUDE/LIB）";
        return env;
    }
}
