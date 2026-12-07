#!/usr/bin/env dotnet
// AOT 链接环境导出（原 env.sh 的替代形态）：
//   eval "$(dotnet tools/aot-probe/env.cs)"
// 打印 PATH/INCLUDE/LIB/AOT_ENV_ARG 的 export 语句；未找到 MSVC 或 Windows SDK 时 exit 1。
// 注意 PATH 必须转成 MSYS 冒号格式（/c/...），否则 eval 进 Git Bash 后按分号解析成一个
// 无效条目，所有命令都找不到（2026-12-07 实测）。INCLUDE/LIB 保持 Windows 分号格式：
// 它们只被透传给 MSVC 链接器，bash 不解析。
#:property PublishAot=false
#:include ../scripts/Shared/*.cs
#:include ../scripts/Checks/AotEnvironment.cs

Tool.EnterRepo();
var env = AotEnvironment.TryFindMsvcEnv(out var note);
if (env is null)
{
    return 1;
}

Console.WriteLine($"export PATH=\"{ToMsysPathList(env["PATH"])}\"");
Console.WriteLine($"export INCLUDE=\"{env["INCLUDE"]}\"");
Console.WriteLine($"export LIB=\"{env["LIB"]}\"");
Console.WriteLine("export AOT_ENV_ARG=\"-p:IlcUseEnvironmentalTools=true\"");
Console.Error.WriteLine($"aot env: {note}");
return 0;

static string ToMsysPathList(string windowsPathList)
{
    var converted = windowsPathList
        .Split(';', StringSplitOptions.RemoveEmptyEntries)
        .Select(part =>
        {
            if (part.Length >= 2 && char.IsLetter(part[0]) && part[1] == ':')
            {
                return "/" + char.ToLowerInvariant(part[0]) + part[2..].Replace('\\', '/');
            }

            return part.Replace('\\', '/');
        });
    return string.Join(':', converted);
}
