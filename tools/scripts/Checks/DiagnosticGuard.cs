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

    // TP17 子集：只冻结 [ThreadStatic] 计时结果；跨线程 Profile/Phase 开关仍由探针兼容面保留，
    // 本门禁以字段总数上限防无约束新增，不在本批改名或迁移语义开关。
    private static readonly HashSet<string> AllowedThreadStaticDiagnosticFields = new(StringComparer.Ordinal)
    {
        "Diagnostics.cs:Timing",
        "JpegDecoder.cs:LastPhaseMs",
        "JpegDecoder.cs:LastEntropySplit",
        "LzwDecoder.cs:LastExpandMs",
        "LzwDecoder.cs:LastLzwMs",
        "PngDecoder.cs:LastExpandMs",
        "PngDecoder.cs:LastPhaseMs",
        "PngEncoder.cs:LastPhaseMs",
        "PngParser.cs:LastCrcBytes",
        "PngParser.cs:LastCrcMs",
        "Vp8Decoder.Diagnostics.cs:LastPhaseMs",
        "Vp8lDecoder.cs:LastPhaseMs",
    };

    // 当前基线 36；上限即基线，新增诊断字段须先削减或登记裁决后调高。
    private const int MaxDiagnosticFields = 36;

    public static int Run(string[] args)
    {
        var root = args.Length > 0 ? args[0] : "src";
        var violations = new List<string>();
        var diagnosticFields = 0;
        foreach (var file in Tool.WalkCs(root))
        {
            var fileName = Path.GetFileName(file);
            if (Allow.Contains(fileName))
            {
                continue;
            }

            var lines = Tool.ReadText(file).Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i].TrimEnd('\r');
                if (line.Contains("Stopwatch.StartNew()", StringComparison.Ordinal) && !line.Contains('?'))
                {
                    violations.Add($"{Tool.Rel(file)}:{i + 1}: {line.Trim()}");
                }

                if (IsDiagnosticField(line, out var threadStatic, out _))
                {
                    diagnosticFields++;
                    if (threadStatic && !AllowedThreadStaticDiagnosticFields.Contains($"{fileName}:{FieldName(line)}"))
                    {
                        violations.Add($"{Tool.Rel(file)}:{i + 1}: 未登记的 [ThreadStatic] 诊断字段（新增须先登记到 DiagnosticGuard 白名单）：{line.Trim()}");
                    }
                }
            }
        }

        if (diagnosticFields > MaxDiagnosticFields)
        {
            violations.Add($"诊断字段总数 {diagnosticFields} 超过上限 {MaxDiagnosticFields}（新增诊断字段须先削减或登记裁决）");
        }

        if (violations.Count == 0)
        {
            Console.Error.WriteLine($"diagnostic-guard: PASS（扫描 {root}，生产源码无无条件 Stopwatch；诊断字段 {diagnosticFields}）");
            return Tool.Ok;
        }

        Console.Error.WriteLine("diagnostic-guard: FAIL（发现无条件 Stopwatch 或未登记诊断字段）：");
        foreach (var violation in violations)
        {
            Console.Error.WriteLine("  " + violation);
        }

        return Tool.Fail;
    }

    private static string FieldName(string line)
    {
        var trimmed = line.Trim();
        var equals = trimmed.IndexOf('=');
        var semicolon = trimmed.IndexOf(';');
        var end = semicolon >= 0 ? semicolon : trimmed.Length;
        if (equals >= 0 && equals < end) end = equals;
        var head = trimmed[..end].TrimEnd();
        var lastSpace = head.LastIndexOf(' ');
        return lastSpace >= 0 ? head[(lastSpace + 1)..] : head;
    }

    private static bool IsDiagnosticField(string line, out bool threadStatic, out string name)
    {
        threadStatic = line.Contains("[ThreadStatic]", StringComparison.Ordinal);
        name = FieldName(line);
        if (!line.Contains("internal static", StringComparison.Ordinal)) return false;
        if (line.Contains("readonly", StringComparison.Ordinal)) return false;
        if (line.Contains('(')) return false;
        return name.StartsWith("Last", StringComparison.Ordinal)
            || name.EndsWith("Ms", StringComparison.Ordinal)
            || name.Contains("Phase", StringComparison.Ordinal)
            || name.StartsWith("Capture", StringComparison.Ordinal)
            || (name.Contains("Profile", StringComparison.Ordinal) && line.Contains("bool", StringComparison.Ordinal));
    }
}
