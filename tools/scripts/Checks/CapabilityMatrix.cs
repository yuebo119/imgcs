// 能力矩阵的一致性门禁（ADR-022 决策 1）。
// 唯一事实源是 src/ImgCs.Core/Capabilities/CodecCapabilityTable.cs；
// 本脚本由源码生成 docs/capability-matrix.md，不解析自然语言文档。
// 用法：
//   dotnet tools/scripts/capability-matrix.cs           打印生成的矩阵
//   dotnet tools/scripts/capability-matrix.cs --write   写入 docs/capability-matrix.md
//   dotnet tools/scripts/capability-matrix.cs --check   校验文件与源码一致（不一致 exit 1）
using System.Text.RegularExpressions;

internal static class CapabilityMatrix
{
    public const string SourcePath = "src/ImgCs.Core/Capabilities/CodecCapabilityTable.cs";
    public const string TargetPath = "docs/capability-matrix.md";

    // All8 是表内常量：Info | Rgba8。
    private static readonly Dictionary<string, string[]> ConstantExpansion = new(StringComparer.Ordinal)
    {
        ["All8"] = ["Info", "Rgba8"],
    };

    public static int Run(string[] args)
    {
        var checkOnly = args.Contains("--check");
        var write = args.Contains("--write");

        var source = Tool.ReadText(SourcePath);
        var entries = ParseEntries(source);
        if (entries.Count == 0)
        {
            Console.Error.WriteLine($"未从 {SourcePath} 解析到任何条目，表结构可能已变更。");
            return Tool.Fail;
        }

        var content = Render(entries);

        if (write)
        {
            Tool.WriteText(TargetPath, content);
            Console.WriteLine($"已写入 {TargetPath}（{entries.Count} 个格式）");
            return Tool.Ok;
        }

        if (checkOnly)
        {
            if (!File.Exists(TargetPath))
            {
                Console.Error.WriteLine($"缺少 {TargetPath}，先运行 dotnet tools/scripts/capability-matrix.cs --write");
                return Tool.Fail;
            }

            var actual = Tool.ReadText(TargetPath).Replace("\r\n", "\n");
            if (actual != content)
            {
                Console.Error.WriteLine($"{TargetPath} 与能力表不一致，重新运行 dotnet tools/scripts/capability-matrix.cs --write");
                return Tool.Fail;
            }

            Console.WriteLine($"能力矩阵一致（{entries.Count} 个格式）");
            return Tool.Ok;
        }

        // 与旧 console.log(content) 对齐：content 本身以 \n 结尾，console.log 再追加一个换行。
        Console.Write(content + "\n");
        return Tool.Ok;
    }

    /// <summary>从能力位派生「选项效果」列（DX-04）：解码形态选项与编码参数由位集声明，不手写。</summary>
    private static string OptionEffects(List<string> decode, List<string> encode)
    {
        var effects = new List<string>();
        if (decode.Contains("Orientation")) effects.Add("ApplyOrientation");
        if (decode.Contains("Scale")) effects.Add("ScaleDenom");
        if (encode.Contains("Metadata")) effects.Add("元数据写回");
        if (encode.Contains("Lossy")) effects.Add("Quality");
        if (encode.Contains("Frames")) effects.Add("帧序列");
        return effects.Count == 0 ? "—" : string.Join("、", effects);
    }

    private static List<(string Format, List<string> Decode, List<string> Encode)> ParseEntries(string text)
    {
        var entries = new List<(string Format, List<string> Decode, List<string> Encode)>();
        var rowPattern = new Regex(@"new\(\s*ImageFormat\.(\w+)\s*,\s*([^,]+?)\s*,\s*([^,]+?)\s*\)");
        foreach (Match match in rowPattern.Matches(text))
        {
            var format = match.Groups[1].Value;
            if (format == "Unknown")
            {
                continue;
            }

            entries.Add((format, Expand(match.Groups[2].Value, "DecodeCapability"), Expand(match.Groups[3].Value, "EncodeCapability")));
        }

        return entries;
    }

    private static List<string> Expand(string raw, string prefix)
    {
        var bits = new List<string>();
        foreach (var token in raw.Split('|'))
        {
            var name = token.Trim();
            if (name.StartsWith(prefix + ".", StringComparison.Ordinal))
            {
                bits.Add(name[(prefix.Length + 1)..]);
            }
            else if (ConstantExpansion.TryGetValue(name, out var expansion))
            {
                bits.AddRange(expansion);
            }
            else if (name.Length != 0)
            {
                throw new InvalidOperationException($"无法识别的能力表达式: {name}");
            }
        }

        return bits;
    }

    private static string Render(List<(string Format, List<string> Decode, List<string> Encode)> entries)
    {
        var lines = new List<string>
        {
            "# 能力矩阵（生成产物）",
            "",
            "> 由 `dotnet tools/scripts/capability-matrix.cs --write` 从 `src/ImgCs.Core/Capabilities/CodecCapabilityTable.cs` 生成。",
            "> 请勿手改；能力变化改代码表后重新生成。`--check` 在 CI 与验证入口中校验一致性。",
            "",
            "| 格式 | 解码能力 | 编码能力 | 选项效果 |",
            "|---|---|---|---|",
        };
        foreach (var (format, decode, encode) in entries)
        {
            var optionEffects = OptionEffects(decode, encode);
            lines.Add($"| {format} | {(decode.Count > 0 ? string.Join(", ", decode) : "None")} | {(encode.Count > 0 ? string.Join(", ", encode) : "None")} | {optionEffects} |");
        }

        lines.Add("");
        lines.Add("## 能力位含义");
        lines.Add("");
        lines.Add("| 能力位 | 含义 |");
        lines.Add("|---|---|");
        lines.Add("| Info | 读头信息 |");
        lines.Add("| Rgba8 | 整图 8 位解码（含 16 位布局的兼容升位路径） |");
        lines.Add("| Window | 行窗口区域快路径 |");
        lines.Add("| Depth16 | 直写 16 位（保留位，本轮无格式声明） |");
        lines.Add("| Float32 | 浮点输出域 |");
        lines.Add("| Frames | 帧枚举 |");
        lines.Add("| Pages | 多页读取 |");
        lines.Add("| Metadata | 元数据块 |");
        lines.Add("| Orientation | `ApplyOrientation` 生效 |");
        lines.Add("| Scale | `ScaleDenom` 生效 |");
        lines.Add("| Rgba8（编码） | 从 RGBA8 编码 |");
        lines.Add("| Float32（编码） | 从 RGBA float 编码 |");
        lines.Add("| Frames（编码） | 多尺寸图标编码 |");
        lines.Add("| Tiles（编码） | 平铺编码 |");
        lines.Add("| Lossy（编码） | 有损编码 |");
        lines.Add("");
        return string.Join('\n', lines);
    }
}
