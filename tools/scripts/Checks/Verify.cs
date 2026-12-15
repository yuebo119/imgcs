// 验证入口（T-M0-14）：一条命令串起构建、测试、架构测试、AOT、EPSL 对账与 bench 自检。
// 用法：
//   dotnet tools/scripts/verify.cs                 全量
//   dotnet tools/scripts/verify.cs --format jpeg   该格式的 DoD 子集（对拍/截断/畸形/分配/AOT 用例）
//   dotnet tools/scripts/verify.cs --fast          跳过 AOT 与对账之外的耗时步骤（仍跑构建与测试）
// 退出码：任一步失败为非 0；AOT 因环境缺 MSVC 而无法链接时记为 SKIP（见 perf-budgets 4.1）。
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

internal static class Verify
{
    private const string LogDir = "bench/logs";

    public static int Run(string[] args)
    {
        var format = "";
        var fast = false;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--format":
                    if (i + 1 >= args.Length)
                    {
                        Console.Error.WriteLine("--format 缺少参数");
                        return Tool.Usage;
                    }

                    format = args[++i];
                    break;
                case "--fast":
                    fast = true;
                    break;
                default:
                    Console.Error.WriteLine($"未知参数：{args[i]}");
                    return Tool.Usage;
            }
        }

        Directory.CreateDirectory(LogDir);
        Directory.CreateDirectory("bench/reports");
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var failures = 0;
        var skips = 0;
        var summary = new List<string>();
        var stepName = "";
        var stepT0 = Stopwatch.GetTimestamp();

        void StepStart(string name)
        {
            stepName = name;
            stepT0 = Stopwatch.GetTimestamp();
            Console.WriteLine($"\n== {name} ==");
        }

        void StepEnd(string status)
        {
            var elapsed = (long)Math.Round((Stopwatch.GetTimestamp() - stepT0) / (double)Stopwatch.Frequency);
            summary.Add($"{stepName,-34} {status,-6} {elapsed}s");
            if (status == "FAIL")
            {
                failures++;
            }

            if (status == "SKIP")
            {
                skips++;
            }

            Console.WriteLine($"-- {stepName}: {status} ({elapsed}s)");
        }

        string LogPath(string name) => Path.Combine(LogDir, $"{name}-{stamp}.log");

        string RunLogged(string name, string exe, List<string> runArgs, string? cwd = null, IReadOnlyDictionary<string, string>? env = null)
        {
            var (code, stdout, stderr) = Tool.Run(exe, runArgs, cwd, 0, env);
            var text = stdout + stderr;
            Tool.WriteText(LogPath(name), text);
            LastExit = code;
            return text;
        }

        void Tail(string text, int count)
        {
            var lines = text.Replace("\r\n", "\n").Split('\n');
            foreach (var line in lines.Skip(Math.Max(0, lines.Length - count)).Where(line => line.Length > 0))
            {
                Console.WriteLine(line);
            }
        }

        var buildExit = 0;
        var fetchExit = 0;

        // 0) 对照包按需下载（不写在工程文件与 CPM，构建前生成注入清单）
        StepStart("对照包下载（fetch-refs）");
        var fetchLog = RunLogged("verify-fetch-refs", "dotnet", ["tools/scripts/fetch-refs.cs"]);
        fetchExit = LastExit;
        if (fetchExit == 0)
        {
            StepEnd("OK");
        }
        else
        {
            Tail(fetchLog, 20);
            StepEnd("FAIL");
        }

        // 1) Release 构建
        if (fetchExit == 0)
        {
            StepStart("构建（Release）");
            var buildLog = RunLogged("verify-build", "dotnet", ["build", "-c", "Release"]);
            buildExit = LastExit;
            if (buildExit == 0)
            {
                StepEnd("OK");
            }
            else
            {
                Tail(buildLog, 20);
                StepEnd("FAIL");
            }
        }
        else
        {
            Console.WriteLine("== 构建（Release）==（对照包下载失败，跳过）");
            buildExit = 1;
        }

        // 2) 全部测试
        if (buildExit == 0)
        {
            StepStart(format.Length > 0 ? $"测试（{format} 子集）" : "测试（dotnet test）");
            var testArgs = new List<string> { "test", "-c", "Release", "--no-build" };
            if (format.Length > 0)
            {
                testArgs.Add("--filter");
                testArgs.Add($"Category={format}");
            }

            var testLog = RunLogged("verify-test", "dotnet", testArgs);
            var testExit = LastExit;
            if (testExit == 0)
            {
                foreach (var line in testLog.Replace("\r\n", "\n").Split('\n').Where(line => Regex.IsMatch(line, "总计|失败:|成功:")).TakeLast(3))
                {
                    Console.WriteLine(line);
                }

                StepEnd("OK");
            }
            else if (format.Length > 0 && Regex.IsMatch(testLog, "没有发现测试|No test"))
            {
                Console.WriteLine($"该格式用例尚未接入：{format}");
                StepEnd("FAIL");
            }
            else
            {
                Tail(testLog, 25);
                StepEnd("FAIL");
            }
        }

        // 3) 架构测试（与全量测试重复，但作为独立门禁单独报告）
        if (buildExit == 0 && format.Length == 0)
        {
            StepStart("架构测试（依赖方向）");
            var archLog = RunLogged("verify-arch", "dotnet", ["test", "tests/ImgCs.ArchitectureTests", "-c", "Release", "--no-build"]);
            if (LastExit == 0)
            {
                StepEnd("OK");
            }
            else
            {
                Tail(archLog, 20);
                StepEnd("FAIL");
            }
        }

        // 4) AOT 发布与探针
        if (!fast)
        {
            StepStart("AOT 发布与探针");
            // 本机的 VS 未注册到 vswhere，但 MSVC 与 Windows SDK 齐全：探测后把 PATH/INCLUDE/LIB
            // 挂到 publish 进程环境（LIB 必须与 publish 同环境链，否则 LNK1181）。
            var msvcEnv = AotEnvironment.TryFindMsvcEnv(out var msvcNote);
            if (msvcEnv is not null)
            {
                Console.WriteLine($"aot env: {msvcNote}");
            }

            var aotLogName = "verify-aot";
            var publishArgs = new List<string>
            {
                "publish", "tools/aot-probe/ImgCs.AotProbe", "-c", "Release", "-r", "win-x64", "-p:PublishAot=true",
            };
            if (msvcEnv is not null)
            {
                publishArgs.Add("-p:IlcUseEnvironmentalTools=true");
            }

            var aotLog = RunLogged(aotLogName, "dotnet", publishArgs, env: msvcEnv);
            var aotExit = LastExit;
            if (aotExit == 0)
            {
                var probeExe = "tools/aot-probe/ImgCs.AotProbe/bin/Release/net11.0/win-x64/publish/ImgCs.AotProbe.exe";
                var (probeExit, probeOut, probeErr) = Tool.Run(probeExe, [], timeoutMs: 120_000);
                File.AppendAllText(LogPath(aotLogName), probeOut + probeErr);
                if (probeExit == 0)
                {
                    StepEnd("OK");
                }
                else
                {
                    Tail(probeOut + probeErr, 10);
                    StepEnd("FAIL");
                }
            }
            else if (Regex.IsMatch(aotLog, @"vswhere\.exe failed to locate Visual Studio|VC\.Tools\.x86\.x64"))
            {
                Console.WriteLine("环境缺少 MSVC 链接器，AOT 链接阶段跳过（结论见 bench/reports/aot-probe-*.md 与 perf-budgets 4.1）");
                StepEnd("SKIP");
            }
            else
            {
                Tail(aotLog, 10);
                StepEnd("FAIL");
            }
        }
        else
        {
            Console.WriteLine("== AOT 发布与探针 ==（--fast 跳过）");
        }

        // 5) EPSL 对账
        if (!fast)
        {
            StepStart("EPSL 对账（eps-perf-check）");
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var epsLog = RunLogged("verify-eps", "node", [Path.Combine(home, ".zcode", "scripts", "eps-perf-check.mjs"), "--project", "."]);
            if (LastExit == 0)
            {
                foreach (var line in epsLog.Replace("\r\n", "\n").Split('\n').Where(line => Regex.IsMatch(line, "结果：|基准类数|基准类接入")).TakeLast(4))
                {
                    Console.WriteLine(line);
                }

                StepEnd("OK");
            }
            else
            {
                Tail(epsLog, 20);
                StepEnd("FAIL");
            }
        }

        // 6) bench 自检五项
        if (buildExit == 0)
        {
            StepStart("bench 自检五项");
            var selfcheckLog = RunLogged("verify-selfcheck", "dotnet", ["run", "-c", "Release", "--no-build", "--project", "bench/ImgCs.Benchmarks", "--", "--selfcheck", "all"]);
            foreach (var line in selfcheckLog.Replace("\r\n", "\n").Split('\n').Where(line => Regex.IsMatch(line, "^\\[selfcheck|自检五项")).TakeLast(6))
            {
                Console.WriteLine(line);
            }

            StepEnd(LastExit == 0 ? "OK" : "FAIL");
        }

        // 7) NR-06 名称扫描（确定性检查：提交信息全历史正文 + 源码/文档正文；允许位置见 CR-07）
        StepStart("NR-06 名称扫描");
        var nameScanLog = RunLogged("verify-namescan", "dotnet", ["tools/scripts/name-scan.cs"]);
        if (LastExit == 0)
        {
            foreach (var line in nameScanLog.Replace("\r\n", "\n").Split('\n').Where(line => Regex.IsMatch(line, "零命中|扫描通过")).TakeLast(3))
            {
                Console.WriteLine(line);
            }

            StepEnd("OK");
        }
        else
        {
            Tail(nameScanLog, 20);
            StepEnd("FAIL");
        }

        // 8) 内核登记表校验（ADR-009 验证体系 V5）：文件头合法 + BL 编号可查 + 登记表与源码一致
        StepStart("内核登记校验（kernel-index）");
        var kernelLog = RunLogged("verify-kernel-index", "dotnet", ["tools/scripts/kernel-index.cs", "--check"]);
        if (LastExit == 0)
        {
            foreach (var line in kernelLog.Replace("\r\n", "\n").Split('\n').Where(line => line.Contains("通过", StringComparison.Ordinal)).TakeLast(2))
            {
                Console.WriteLine(line);
            }

            StepEnd("OK");
        }
        else
        {
            Tail(kernelLog, 20);
            StepEnd("FAIL");
        }

        // 9) 诊断代码门禁：生产源码不得无条件启动 Stopwatch（架构卫生，零分配目标）
        StepStart("诊断代码门禁（diagnostic-guard）");
        var diagnosticLog = RunLogged("verify-diagnostic", "dotnet", ["tools/scripts/diagnostic-guard.cs"]);
        if (LastExit == 0)
        {
            foreach (var line in diagnosticLog.Replace("\r\n", "\n").Split('\n').Where(line => line.Contains("PASS", StringComparison.Ordinal)).TakeLast(1))
            {
                Console.WriteLine(line);
            }

            StepEnd("OK");
        }
        else
        {
            Console.WriteLine(diagnosticLog.TrimEnd('\n'));
            StepEnd("FAIL");
        }

        // 10) 公开 API 门禁：唯一标准签名，无旧重载、Obsolete 与兼容命名
        StepStart("公开 API 门禁（api-surface）");
        var apiLog = RunLogged("verify-api-surface", "dotnet", ["tools/scripts/api-surface.cs", "--check"]);
        if (LastExit == 0)
        {
            foreach (var line in apiLog.Replace("\r\n", "\n").Split('\n').Where(line => line.Contains("PASS", StringComparison.Ordinal)).TakeLast(1))
            {
                Console.WriteLine(line);
            }

            StepEnd("OK");
        }
        else
        {
            Console.WriteLine(apiLog.TrimEnd('\n'));
            StepEnd("FAIL");
        }

        // 11) 能力矩阵一致性（ADR-022）：docs/capability-matrix.md 必须与 CodecCapabilityTable 一致
        StepStart("能力矩阵一致性（capability-matrix）");
        var capabilityLog = RunLogged("verify-capability", "dotnet", ["tools/scripts/capability-matrix.cs", "--check"]);
        if (LastExit == 0)
        {
            foreach (var line in capabilityLog.Replace("\r\n", "\n").Split('\n').Where(line => line.Contains("一致", StringComparison.Ordinal)).TakeLast(1))
            {
                Console.WriteLine(line);
            }

            StepEnd("OK");
        }
        else
        {
            Console.WriteLine(capabilityLog.TrimEnd('\n'));
            StepEnd("FAIL");
        }

        // 12) 文件规模门禁（ADR-022 决策 4）：超过 400 行且未登记基线即红
        StepStart("文件规模门禁（file-size）");
        var fileSizeLog = RunLogged("verify-file-size", "dotnet", ["tools/scripts/file-size-check.cs", "--check"]);
        if (LastExit == 0)
        {
            foreach (var line in fileSizeLog.Replace("\r\n", "\n").Split('\n').Where(line => line.Contains("通过", StringComparison.Ordinal)).TakeLast(1))
            {
                Console.WriteLine(line);
            }

            StepEnd("OK");
        }
        else
        {
            Console.WriteLine(fileSizeLog.TrimEnd('\n'));
            StepEnd("FAIL");
        }

        // 13) 命名门禁（ADR-022 决策 4）：文件名与顶层类型不匹配且未登记基线即红
        StepStart("命名门禁（naming）");
        var namingLog = RunLogged("verify-naming", "dotnet", ["tools/scripts/naming-check.cs", "--check"]);
        if (LastExit == 0)
        {
            foreach (var line in namingLog.Replace("\r\n", "\n").Split('\n').Where(line => line.Contains("通过", StringComparison.Ordinal)).TakeLast(1))
            {
                Console.WriteLine(line);
            }

            StepEnd("OK");
        }
        else
        {
            Console.WriteLine(namingLog.TrimEnd('\n'));
            StepEnd("FAIL");
        }

        // 14) 架构不变量（2026-12-02）：codec 入口签名、门面参数上限、请求字段只增不改、能力表覆盖
        StepStart("架构不变量（arch-invariants）");
        var archInvariantsLog = RunLogged("verify-arch-invariants", "dotnet", ["tools/scripts/arch-invariants.cs", "--check"]);
        if (LastExit == 0)
        {
            foreach (var line in archInvariantsLog.Replace("\r\n", "\n").Split('\n').Where(line => line.Contains("通过", StringComparison.Ordinal)).TakeLast(1))
            {
                Console.WriteLine(line);
            }

            StepEnd("OK");
        }
        else
        {
            Console.WriteLine(archInvariantsLog.TrimEnd('\n'));
            StepEnd("FAIL");
        }

        // 15) AOT 产物跑 bench 自检：2026-11-20 处置为不适用（见旧 verify.sh 注释，此处不重复）

        // 16) 跨平台构建（NFR-06）：产品代码必须能发布到 linux-arm64，且产物 PE Machine 为 ARM64。
        // 关闭 PublishAot 只验证托管发布形态：跨 OS 的 AOT 原生编译不受支持，ARM64 原生运行仍需对应硬件。
        StepStart("跨平台构建（linux-arm64）");
        var armLog = RunLogged("verify-arm64", "dotnet", ["publish", "src/ImgCs/ImgCs.csproj", "-r", "linux-arm64", "-c", "Release", "-p:PublishAot=false"]);
        var armExit = LastExit;
        var armDll = "src/ImgCs/bin/Release/net11.0/linux-arm64/publish/ImgCs.dll";
        if (armExit == 0 && File.Exists(armDll))
        {
            var armMachine = PeMachine(armDll);
            if (armMachine == "0xaa64")
            {
                Console.WriteLine($"产物 PE Machine={armMachine}（ARM64）");
                StepEnd("OK");
            }
            else
            {
                Console.WriteLine($"产物 PE Machine={armMachine}，期望 0xaa64（ARM64）：PlatformTarget 可能回归");
                StepEnd("FAIL");
            }
        }
        else
        {
            Tail(armLog, 20);
            StepEnd("FAIL");
        }

        // 17) 文档符号存在性（任务 O-11）：文档里的本库类型名必须在源码中有定义。fail-closed。
        StepStart("文档符号存在性（doc-symbol-check）");
        var docSymbolLog = RunLogged("verify-doc-symbol", "dotnet", ["tools/scripts/doc-symbol-check.cs", "--check"]);
        if (LastExit == 0)
        {
            foreach (var line in docSymbolLog.Replace("\r\n", "\n").Split('\n').Where(line => line.Contains("通过", StringComparison.Ordinal)).TakeLast(1))
            {
                Console.WriteLine(line);
            }

            StepEnd("OK");
        }
        else
        {
            Console.WriteLine(docSymbolLog.TrimEnd('\n'));
            StepEnd("FAIL");
        }

        // 18) 包面（任务 O-23）：dotnet pack 只能产出三个入口包，多一个或少一个都红。fail-closed。
        StepStart("包面（pack-check）");
        var packLog = RunLogged("verify-pack-check", "dotnet", ["tools/scripts/pack-check.cs", "--check"]);
        if (LastExit == 0)
        {
            foreach (var line in packLog.Replace("\r\n", "\n").Split('\n').Where(line => line.Contains("包面通过", StringComparison.Ordinal)).TakeLast(1))
            {
                Console.WriteLine(line);
            }

            StepEnd("OK");
        }
        else
        {
            Console.WriteLine(packLog.TrimEnd('\n'));
            StepEnd("FAIL");
        }

        // 19) 变异回放（任务 O-24，T-V03 接入）：测试强度门禁。
        StepStart("变异回放（mutation-replay）");
        var mutationLog = RunLogged("verify-mutation", "dotnet", ["tools/scripts/mutation-replay.cs"]);
        if (LastExit == 0)
        {
            foreach (var line in mutationLog.Replace("\r\n", "\n").Split('\n').Where(line => line.StartsWith("变异体", StringComparison.Ordinal)).TakeLast(1))
            {
                Console.WriteLine(line);
            }

            StepEnd("OK");
        }
        else
        {
            Tail(string.Join('\n', mutationLog.Replace("\r\n", "\n").Split('\n').Where(line => Regex.IsMatch(line, "SURVIVED|恢复失败|基线测试"))), 10);
            StepEnd("FAIL");
        }

        // 20) 判定批有效性（T-V03）：最近两批入库判定批的结构完整性（fromStreams/quick/键集合/带宽塌陷）。
        StepStart("判定批有效性（compare-batches）");
        var batchesLog = RunLogged("verify-batches", "dotnet", ["tools/scripts/compare-batches.cs", "--check-latest"]);
        if (LastExit == 0)
        {
            foreach (var line in batchesLog.Replace("\r\n", "\n").Split('\n').Where(line => line.Contains("批有效性", StringComparison.Ordinal)).TakeLast(1))
            {
                Console.WriteLine(line);
            }

            StepEnd("OK");
        }
        else
        {
            Console.WriteLine(batchesLog.TrimEnd('\n'));
            StepEnd("FAIL");
        }

        // 21) 错误模型一致性（ADR-024）：三套错误枚举通用概念同数值、同枚举数值不重复、旧名不复活。
        StepStart("错误模型一致性（error-model-check）");
        var errorModelLog = RunLogged("verify-error-model", "dotnet", ["tools/scripts/error-model-check.cs", "--check"]);
        if (LastExit == 0)
        {
            foreach (var line in errorModelLog.Replace("\r\n", "\n").Split('\n').Where(line => line.Contains("门禁通过", StringComparison.Ordinal)).TakeLast(1))
            {
                Console.WriteLine(line);
            }

            StepEnd("OK");
        }
        else
        {
            Console.WriteLine(errorModelLog.TrimEnd('\n'));
            StepEnd("FAIL");
        }

        // 22) 阈值分布一致性：perf-thresholds.md §7 最后一行声明的四态分布必须与表格实测一致。
        // 2026-12-07 接入：6bdf7aa 改了 WebP-lossy 判定列但未同步 §7 声明，该脚本此前不在任何
        // 流程里，漂移无人发现（旧 node 脚本同样红）。fail-closed。
        StepStart("阈值分布一致性（threshold-tally）");
        var tallyLog = RunLogged("verify-threshold-tally", "dotnet", ["tools/scripts/threshold-tally.cs", "--check"]);
        if (LastExit == 0)
        {
            foreach (var line in tallyLog.Replace("\r\n", "\n").Split('\n').Where(line => line.Contains("分布声明与实测一致", StringComparison.Ordinal)).TakeLast(1))
            {
                Console.WriteLine(line);
            }

            StepEnd("OK");
        }
        else
        {
            Console.WriteLine(tallyLog.TrimEnd('\n'));
            StepEnd("FAIL");
        }

        Console.WriteLine();
        Console.WriteLine("================ 汇总 ================");
        foreach (var line in summary)
        {
            Console.WriteLine(line);
        }

        Console.WriteLine("--------------------------------------");
        Console.WriteLine($"失败 {failures} 步，跳过 {skips} 步，日志目录 {LogDir}（时间戳 {stamp}）");
        return failures == 0 ? Tool.Ok : Tool.Fail;
    }

    // 供 RunLogged 传递退出码（嵌套函数无法直接返回多值，保持与 shell 版同构）。
    private static int LastExit;

    /** 读 PE 头的 Machine 字段（等价旧 node -e 实现）。 */
    private static string PeMachine(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var lfanew = BitConverter.ToInt32(bytes, 0x3c);
        var machine = BitConverter.ToUInt16(bytes, lfanew + 4);
        return "0x" + machine.ToString("x", CultureInfo.InvariantCulture);
    }
}
