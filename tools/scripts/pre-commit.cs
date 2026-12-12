#!/usr/bin/env dotnet
// 提交级静态门禁（G-7）。本地唯一自动执行点；CI 另跑 verify 全量。
// 目标 5 秒内：只跑静态脚本与增量构建，不跑测试。
// 单进程依次跑七项检查，每项输出先缓冲，失败时打印末尾 20 行（等价旧 /tmp 日志形态）。
#:property PublishAot=false
#:include Shared/*.cs
#:include Checks/FileSizeCheck.cs
#:include Checks/NamingCheck.cs
#:include Checks/ErrorModelCheck.cs
#:include Checks/ArchInvariants.cs
#:include Checks/ApiSurface.cs
#:include Checks/CapabilityMatrix.cs
#:include Checks/ReadmeFormats.cs

Tool.EnterRepo();

var failed = false;

void RunCheck(string name, Func<int> check)
{
    var buffer = new StringWriter();
    var oldOut = Console.Out;
    var oldErr = Console.Error;
    Console.SetOut(buffer);
    Console.SetError(buffer);
    int code;
    try
    {
        code = check();
    }
    finally
    {
        Console.SetOut(oldOut);
        Console.SetError(oldErr);
    }

    if (code == 0)
    {
        return;
    }

    Console.Error.WriteLine($"提交被拒绝：{name} 未通过。");
    var lines = buffer.ToString().Replace("\r\n", "\n").Split('\n');
    foreach (var line in lines.Skip(Math.Max(0, lines.Length - 20)).Where(line => line.Length > 0))
    {
        Console.Error.WriteLine(line);
    }

    failed = true;
}

RunCheck("文件规模", () => FileSizeCheck.Run(["--check"]));
RunCheck("命名与职责", () => NamingCheck.Run(["--check"]));
RunCheck("错误模型", () => ErrorModelCheck.Run(["--check"]));
RunCheck("架构不变量", () => ArchInvariants.Run(["--check"]));
RunCheck("公开 API", () => ApiSurface.Run(["--check"]));
RunCheck("能力矩阵", () => CapabilityMatrix.Run(["--check"]));
RunCheck("README 格式清单", () => ReadmeFormats.Run(["--check"]));

if (failed)
{
    Console.Error.WriteLine("");
    Console.Error.WriteLine("修复后重试；紧急绕过用 git commit --no-verify（会留下未参与门禁的提交）。");
    return 1;
}

return 0;
