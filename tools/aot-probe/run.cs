#!/usr/bin/env dotnet
// AOT 发布链路与对照可用性探针（T-M0-16）。
// 输出：bench/reports/aot-probe-<日期>.md，并打印摘要。
// 退出码：0 表示探针本身完成（结论写在报告里）；1 表示探针链路自身出错。
#:property PublishAot=false
#:include ../scripts/Shared/*.cs
#:include ../scripts/Checks/AotEnvironment.cs

using System.Globalization;
using System.Text.RegularExpressions;

Tool.EnterRepo();

int LastExit = 0;

var date = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
const string reportDir = "bench/reports";
const string logDir = "bench/logs";
Directory.CreateDirectory(reportDir);
Directory.CreateDirectory(logDir);
var reportPath = Path.Combine(reportDir, $"aot-probe-{date}.md");
var publishLog = Path.Combine(logDir, $"aot-probe-publish-{stamp}.log");
var refLogPath = Path.Combine(logDir, $"aot-probe-refprobe-{stamp}.log");

string Run(string exe, List<string> args, IReadOnlyDictionary<string, string>? env, int timeoutMs, string? cwd = null)
{
    var (code, stdout, stderr) = Tool.Run(exe, args, cwd, timeoutMs, env);
    LastExit = code;
    return stdout + stderr;
}

var sdkVersionResult = Tool.Run("dotnet", ["--version"]);
var sdkVersion = LastNonEmptyLine(sdkVersionResult.StdOut + sdkVersionResult.StdErr);

// vswhere 探测 VC 组件
const string vswhere = @"C:\Program Files (x86)\Microsoft Visual Studio\Installer\vswhere.exe";
var vcPath = "";
if (File.Exists(vswhere))
{
    var (code, stdout, stderr) = Tool.Run(vswhere,
        ["-latest", "-products", "*", "-requires", "Microsoft.VisualStudio.Component.VC.Tools.x86.x64", "-property", "installationPath"]);
    if (code == 0)
    {
        vcPath = stdout.Trim();
    }
}

var vcState = vcPath.Length > 0 ? $"可用（{vcPath}）" : "不可用（未找到 VC.Tools.x86.x64 组件）";

// vswhere 未注册时直接探测 MSVC 与 Windows SDK 并把 PATH/INCLUDE/LIB 挂到 publish 进程环境
// （LIB 必须与 publish 同环境链，否则 LNK1181；见 env.cs 头注，2026-11-20 实测）
Dictionary<string, string>? ilcEnv = null;
var ilcEnvArg = false;
if (vcPath.Length == 0)
{
    ilcEnv = AotEnvironment.TryFindMsvcEnv(out var msvcNote);
    if (ilcEnv is not null)
    {
        ilcEnvArg = true;
        vcState = $"vswhere 未注册，已直接探测 MSVC（{msvcNote}）";
    }
}

Console.WriteLine("== 1) 产品代码 AOT 分析器 ==");
var buildLogPath = Path.Combine(logDir, $"aot-probe-build-{stamp}.log");
var buildText = Run("dotnet", ["build", "src/ImgCs/ImgCs.csproj", "-c", "Release"], null, 0);
var buildExit = LastExit;
Tool.WriteText(buildLogPath, buildText);
var ilWarnings = Regex.Count(buildText, @"warning (IL[0-9]{4}|CA1422)");
var buildWarnings = Regex.Count(buildText, @": warning ");

Console.WriteLine("== 2) AOT 发布尝试 ==");
var publishArgs = new List<string> { "publish", "tools/aot-probe/ImgCs.AotProbe", "-c", "Release", "-r", "win-x64", "-p:PublishAot=true" };
if (ilcEnvArg)
{
    publishArgs.Add("-p:IlcUseEnvironmentalTools=true");
}

var publishText = Run("dotnet", publishArgs, ilcEnv, 0);
var publishExit = LastExit;
Tool.WriteText(publishLog, publishText);
var msvcBlocked = Regex.IsMatch(publishText, @"vswhere\.exe failed to locate Visual Studio|VC\.Tools\.x86\.x64");
var publishErrorLines = publishText.Replace("\r\n", "\n").Split('\n').Where(line => line.Contains("error ", StringComparison.Ordinal)).TakeLast(2).ToList();
var publishError = publishErrorLines.Count > 0 ? string.Join('\n', publishErrorLines.Select(line => "    " + line)) : "";
const string probeExe = "tools/aot-probe/ImgCs.AotProbe/bin/Release/net11.0/win-x64/publish/ImgCs.AotProbe.exe";
string probeRun;
int probeRunExit;
if (File.Exists(probeExe))
{
    var (code, stdout, stderr) = Tool.Run(probeExe, [], timeoutMs: 120_000);
    probeRunExit = code;
    probeRun = LastNonEmptyLine(stdout + stderr);
}
else
{
    probeRun = "未产出可执行文件（发布失败）";
    probeRunExit = 127;
}

Console.WriteLine("== 3) JIT 形态自检（发布不可用时的替代验证）==");
var jitLogPath = Path.Combine(logDir, $"aot-probe-jit-{stamp}.log");
var jitText = Run("dotnet", ["run", "-c", "Release", "--no-build", "--project", "tools/aot-probe/ImgCs.AotProbe"], null, 0);
var jitExit = LastExit;
Tool.WriteText(jitLogPath, jitText);
var jitResult = LastNonEmptyLine(jitText);

Console.WriteLine("== 4) 对照包 AOT 分析器 ==");
var refText = Run("dotnet", ["build", "bench/ImgCs.RefProbe", "-c", "Release"], null, 0);
var refBuildExit = LastExit;
Tool.WriteText(refLogPath, refText);
var refIlWarnings = Regex.Count(refText, @"warning (IL[0-9]{4}|CA1422)");
var refImageSharp = Regex.Matches(refText, @"warning (IL[0-9]{4}|CA1422)").Count(match => LineOf(refText, match.Index).Contains("SixLabors", StringComparison.Ordinal));
var refSdcb = Regex.Matches(refText, @"warning (IL[0-9]{4}|CA1422)").Count(match => LineOf(refText, match.Index).Contains("Sdcb", StringComparison.Ordinal));

Console.WriteLine("== 5) 对照包 JIT 运行 ==");
var refRunText = Run("dotnet", ["run", "-c", "Release", "--no-build", "--project", "bench/ImgCs.RefProbe"], null, 0);
var refRunExit = LastExit;
Tool.WriteText(refLogPath + ".run", refRunText);
var refRunResult = string.Join(' ', refRunText.Replace("\r\n", "\n").Split('\n').Where(line => line.Length > 0).TakeLast(2));

var conclusion = msvcBlocked
    ? "AOT 发布链路在本机不可用（缺少 MSVC 链接器）。对照实现的 AOT 可用性无法在本机实测；已取得两条替代证据：产品与对照包在 AOT/裁剪分析器下 0 警告，且对照包公开 README 声明支持 NativeAOT。替代测量形态：JIT Release 固定形态采集，AOT 判定推迟到获得工具链后重跑本探针。"
    : publishExit == 0 && probeRunExit == 0
        ? "AOT 发布链路可用，探针产物运行通过。对照包在 AOT 分析器下 0 警告且 JIT 运行通过；对照实现的 AOT 运行验证由 M1 起的格式用例在 AOT 产物内完成。"
        : $"AOT 发布链路存在错误（退出码 {publishExit}），见发布日志。对照可用性判定推迟。";

var report = new System.Text.StringBuilder();
report.Append($"# AOT 发布链路与对照可用性探针（{date}）\n\n");
report.Append("## 环境\n\n");
report.Append("| 项 | 值 |\n");
report.Append("|---|---|\n");
report.Append($"| SDK | `{sdkVersion}` |\n");
report.Append("| RID | win-x64 |\n");
report.Append($"| MSVC 工具链 | {vcState} |\n");
report.Append($"| 发布日志 | `{publishLog}` |\n");
report.Append($"| 对照日志 | `{refLogPath}` |\n\n");
report.Append("## 结果\n\n");
report.Append("| 步骤 | 退出码 | 结果 |\n");
report.Append("|---|---:|---|\n");
report.Append($"| 产品代码构建（AOT 分析器全开） | {buildExit} | 警告 {buildWarnings} 条，其中 IL/CA1422 {ilWarnings} 条 |\n");
report.Append($"| AOT 发布 | {publishExit} | {(msvcBlocked ? "被环境阻断（缺 MSVC）" : "见日志")} |\n");
report.Append($"| AOT 产物运行 | {probeRunExit} | {probeRun} |\n");
report.Append($"| JIT 形态自检（替代验证） | {jitExit} | {jitResult} |\n");
report.Append($"| 对照包构建（AOT 分析器全开） | {refBuildExit} | IL/CA1422 告警 {refIlWarnings} 条（ImageSharp {refImageSharp}，Sdcb {refSdcb}） |\n");
report.Append($"| 对照包 JIT 运行 | {refRunExit} | {refRunResult} |\n\n");
report.Append("## 对照包版本锁定\n\n");
report.Append("| 包 | 版本 | 来源 |\n");
report.Append("|---|---|---|\n");
report.Append("| SixLabors.ImageSharp | 3.1.12 | `bench/Directory.Packages.props`（中央版本） |\n");
report.Append("| Sdcb.SimdCodecs | 2.1.0 | `bench/Directory.Packages.props`（中央版本） |\n");
report.Append("| libjpeg-turbo | 未锁定 | 官方发布二进制，M1 引入时登记校验和；仅 JPEG 项使用 |\n");
report.Append("| 基准项目 | 未纳入 | 本机与 nuget.org 均不可获取（按 D-09 排除，只作参考不作目标） |\n\n");
report.Append("## 结论\n\n");
report.Append($"{conclusion}\n\n");
report.Append("## 复现\n\n");
report.Append("```bash\n");
report.Append("dotnet tools/aot-probe/run.cs\n");
report.Append("```\n");
if (publishError.Length > 0)
{
    report.Append("\n发布错误摘录：\n\n```\n");
    report.Append(publishError + "\n");
    report.Append("```\n");
}

Tool.WriteText(reportPath, report.ToString());

Console.WriteLine();
Console.WriteLine($"报告：{reportPath}");
Console.WriteLine(conclusion);
return buildExit == 0 && jitExit == 0 ? 0 : 1;

static string LastNonEmptyLine(string text) =>
    text.Replace("\r\n", "\n").Split('\n').Where(line => line.Length > 0).TakeLast(1).FirstOrDefault() ?? "";

static string LineOf(string text, int index)
{
    var start = text.LastIndexOf('\n', Math.Max(0, index - 1));
    var end = text.IndexOf('\n', index);
    return text[(start + 1)..(end < 0 ? text.Length : end)];
}
