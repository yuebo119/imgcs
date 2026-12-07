#!/usr/bin/env dotnet
// AOT 链接环境导出（原 env.sh 的替代形态）：
//   eval "$(dotnet tools/aot-probe/env.cs)"
// 打印 PATH/INCLUDE/LIB/AOT_ENV_ARG 的 export 语句；未找到 MSVC 或 Windows SDK 时 exit 1。
#:property PublishAot=false
#:include ../scripts/Shared/*.cs
#:include ../scripts/Checks/AotEnvironment.cs

Tool.EnterRepo();
var env = AotEnvironment.TryFindMsvcEnv(out var note);
if (env is null)
{
    return 1;
}

Console.WriteLine($"export PATH=\"{env["PATH"]}\"");
Console.WriteLine($"export INCLUDE=\"{env["INCLUDE"]}\"");
Console.WriteLine($"export LIB=\"{env["LIB"]}\"");
Console.WriteLine("export AOT_ENV_ARG=\"-p:IlcUseEnvironmentalTools=true\"");
Console.Error.WriteLine($"aot env: {note}");
return 0;
