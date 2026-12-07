// 诊断代码门禁（架构卫生）：生产源码不得无条件启动 Stopwatch。
//
// 背景：PngDecoder/PngEncoder/JpegDecoder/PngParser/Vp8lEncoder 曾每次解码/编码
// 无条件 `Stopwatch.StartNew()`，每次分配一个对象，违背 FR-D-02 的零分配目标。
// 2026-12-01 架构卫生轮统一改为 `Diagnostics.Timing ? Stopwatch.StartNew() : null`。
//
// 判据：`Stopwatch.StartNew()` 所在行若无 `?` 门控即违规。白名单见 Allow。
// 用法：dotnet tools/scripts/diagnostic-guard.cs [src 目录，缺省 src]
// 退出码：0 = 通过，1 = 有违规。

internal static class DiagnosticGuard
{
    // 白名单：GifCodec 的 phaseWatch 是无条件计时（ADR-009 §6 记录的 GifCodec 例外，
    // 待 GIF 编码进入优化轮随拆分处理）；Diagnostics 自身定义开关，不扫描。
    private static readonly HashSet<string> Allow = new(StringComparer.Ordinal)
    {
        "Diagnostics.cs",
        "GifCodec.cs",
    };

    public static int Run(string[] args)
    {
        var root = args.Length > 0 ? args[0] : "src";
        var violations = new List<string>();
        foreach (var file in Tool.WalkCs(root))
        {
            if (Allow.Contains(Path.GetFileName(file)))
            {
                continue;
            }

            var lines = Tool.ReadText(file).Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i].TrimEnd('\r');
                if (!line.Contains("Stopwatch.StartNew()", StringComparison.Ordinal))
                {
                    continue;
                }

                if (line.Contains('?'))
                {
                    continue;
                }

                violations.Add($"{Tool.Rel(file)}:{i + 1}: {line.Trim()}");
            }
        }

        if (violations.Count == 0)
        {
            Console.Error.WriteLine($"diagnostic-guard: PASS（扫描 {root}，生产源码无无条件 Stopwatch）");
            return Tool.Ok;
        }

        Console.Error.WriteLine("diagnostic-guard: FAIL（发现无条件 Stopwatch，应改为 `Diagnostics.Timing ? Stopwatch.StartNew() : null`）：");
        foreach (var violation in violations)
        {
            Console.Error.WriteLine("  " + violation);
        }

        return Tool.Fail;
    }
}
