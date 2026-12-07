// README 性能概览图：从判定批 JSON 生成精简三柱 SVG 与 Markdown 表格。
// 形态沿用报告模板裁决（2026-11-21）：三柱纯色、同批最快为 1.00、柱顶标毫秒、编码键柱下不标体积。
// 图内只用代称；真名与版本的一次性映射见 tools/scripts/Checks/ReportChart.cs（CR-07 允许位置）。
// 用法：
//   dotnet tools/scripts/readme-perf-chart.cs [--batch <matrix3.json>] [--out docs/assets/perf-overview.svg] [--strict]
// 输出：SVG 文件；--strict 时额外把 Markdown 表格打印到 stdout（README 手工粘贴，避免脚本改文档）。
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

internal static class ReadmePerfChart
{
    public static int Run(string[] args)
    {
        string? ArgOf(string name)
        {
            var index = Array.IndexOf(args, "--" + name);
            return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
        }

        var batchPath = ArgOf("batch") ?? "bench/results/matrix3-1920x1080-20261203-174258.json";
        var outPath = ArgOf("out") ?? "docs/assets/perf-overview.svg";
        var strict = args.Contains("--strict");

        var batch = JsonNode.Parse(Tool.ReadText(batchPath).TrimStart('\uFEFF'))
            ?? throw new InvalidOperationException($"无法解析 {batchPath}");
        var byKey = new Dictionary<string, JsonNode>(StringComparer.Ordinal);
        foreach (var key in (JsonArray)batch["keys"]!)
        {
            var name = key!["key"]!.GetValue<string>();
            byKey[$"{name.Split('@')[0]}:{key["op"]!.GetValue<string>()}"] = key;
        }

        JsonNode Get(string name, string op)
        {
            if (!byKey.TryGetValue($"{name}:{op}", out var key))
            {
                throw new InvalidOperationException($"判定批缺少键：{name}（{op}）");
            }

            // 只接受三侧数据齐全、且 refMs 为项目B 判定基准的键（TABLE/CHART 为固定键集，不含以项目A 为基准的键）。
            var sdcb = key["sdcbMs"];
            var ours = key["oursMs"];
            var reference = key["refMs"];
            if (sdcb is null || ours is null || !(ours.GetValue<double>() > 0) || reference is null || !(reference.GetValue<double>() > 0))
            {
                throw new InvalidOperationException($"键 {name}（{op}）的对照字段不完整：sdcb={sdcb?.ToJsonString() ?? "null"} ref={reference?.ToJsonString() ?? "null"}");
            }

            return key;
        }

        // 图内 6 组：常用格式的解码与编码各取代表项。
        var chart = new (string Label, JsonNode Key)[]
        {
            ("JPEG 解码", Get("JPEG-baseline", "dec")),
            ("PNG 解码", Get("PNG-noninterlaced", "dec")),
            ("WebP 无损解码", Get("WebP-lossless", "dec")),
            ("JPEG 编码", Get("JPEG-baseline", "enc")),
            ("PNG 编码", Get("PNG", "enc")),
            ("WebP 无损编码", Get("WebP-lossless", "enc")),
        };

        // README 精简表 10 行。
        var table = new (string Format, string Op, JsonNode Key)[]
        {
            ("JPEG", "解码", Get("JPEG-baseline", "dec")),
            ("PNG", "解码", Get("PNG-noninterlaced", "dec")),
            ("GIF", "解码", Get("GIF", "dec")),
            ("WebP 无损", "解码", Get("WebP-lossless", "dec")),
            ("WebP 有损", "解码", Get("WebP-lossy", "dec")),
            ("TIFF Deflate", "解码", Get("TIFF-deflate", "dec")),
            ("JPEG", "编码", Get("JPEG-baseline", "enc")),
            ("PNG", "编码", Get("PNG", "enc")),
            ("GIF", "编码", Get("GIF", "enc")),
            ("WebP 无损", "编码", Get("WebP-lossless", "enc")),
        };

        if (strict)
        {
            Console.WriteLine("| 格式 | 操作 | imgcs | 项目A | 项目B | imgcs / 项目B |");
            Console.WriteLine("|---|---|---:|---:|---:|---:|");
            foreach (var (format, op, key) in table)
            {
                var ours = key["oursMs"]!.GetValue<double>();
                var sdcb = key["sdcbMs"]!.GetValue<double>();
                var reference = key["refMs"]!.GetValue<double>();
                Console.WriteLine($"| {format} | {op} | {Ms(ours)} ms | {Ms(sdcb)} ms | {Ms(reference)} ms | {Tool.Fixed(ours / reference, 2)}× |");
            }
        }

        // ---------- SVG ----------
        const int width = 1000;
        const int height = 400;
        const int plotX = 64;
        const int plotY = 36;
        const int plotW = 904;
        const int plotH = 262;
        const int yMax = 4; // 倍数轴上限；超出截断并标实际倍数（WebP 无损编码的项目A柱）
        var groupW = plotW / (double)chart.Length;
        const int barW = 30;
        const int barGap = 7;
        const string oursColor = "#2563eb";
        const string aColor = "#f59e0b";
        const string bColor = "#64748b";
        double YOf(double m) => plotY + plotH - Math.Min(m, yMax) / yMax * plotH;
        double HOf(double m) => Math.Min(m, yMax) / yMax * plotH;

        var bars = new StringBuilder();
        for (var i = 0; i < chart.Length; i++)
        {
            var key = chart[i].Key;
            var ours = key["oursMs"]!.GetValue<double>();
            var sdcb = key["sdcbMs"]!.GetValue<double>();
            var reference = key["refMs"]!.GetValue<double>();
            var values = new (double Time, string Color)[]
            {
                (ours, oursColor),
                (sdcb, aColor),
                (reference, bColor),
            };
            var min = values.Min(value => value.Time);
            var groupX = plotX + i * groupW + (groupW - (barW * 3 + barGap * 2)) / 2.0;
            for (var j = 0; j < values.Length; j++)
            {
                var (time, color) = values[j];
                var multiple = time / min;
                var x = groupX + j * (barW + barGap);
                var y = YOf(multiple);
                var barHeight = HOf(multiple);
                bars.Append($"<rect x=\"{Tool.Fixed(x, 1)}\" y=\"{Tool.Fixed(y, 1)}\" width=\"{barW}\" height=\"{Tool.Fixed(Math.Max(barHeight, 0.5), 1)}\" fill=\"{color}\" rx=\"2\"/>");
                var top = y - 6;
                var text = multiple > yMax ? $"{Tool.Fixed(multiple, 1)}×" : Ms(time);
                bars.Append($"<text x=\"{Tool.Fixed(x + barW / 2.0, 1)}\" y=\"{Tool.Fixed(top, 1)}\" text-anchor=\"middle\" font-size=\"11\" fill=\"#334155\">{text}</text>");
            }
        }

        var axis = new StringBuilder();
        for (var v = 1; v <= yMax; v++)
        {
            var y = YOf(v);
            axis.Append($"<line x1=\"{plotX}\" y1=\"{Tool.Fixed(y, 1)}\" x2=\"{plotX + plotW}\" y2=\"{Tool.Fixed(y, 1)}\" stroke=\"{(v == 1 ? "#94a3b8" : "#e2e8f0")}\" stroke-width=\"{(v == 1 ? "1.2" : "1")}\"/>");
            axis.Append($"<text x=\"{plotX - 10}\" y=\"{Tool.Fixed(y + 4, 1)}\" text-anchor=\"end\" font-size=\"11\" fill=\"#64748b\">{v}×</text>");
        }

        var xLabels = new StringBuilder();
        for (var i = 0; i < chart.Length; i++)
        {
            var centerX = plotX + i * groupW + groupW / 2;
            xLabels.Append($"<text x=\"{Tool.Fixed(centerX, 1)}\" y=\"{plotY + plotH + 24}\" text-anchor=\"middle\" font-size=\"12\" fill=\"#334155\">{Escape(chart[i].Label)}</text>");
        }

        // 旧模板以换行开头、以 </g> 结尾（无尾换行），这里显式拼接保持逐字节一致。
        var legend = "\n" + $"""
<g font-size="12" fill="#334155">
  <rect x="{plotX}" y="{height - 62}" width="12" height="12" fill="{oursColor}" rx="2"/><text x="{plotX + 18}" y="{height - 52}">imgcs</text>
  <rect x="{plotX + 84}" y="{height - 62}" width="12" height="12" fill="{aColor}" rx="2"/><text x="{plotX + 102}" y="{height - 52}">项目A</text>
  <rect x="{plotX + 168}" y="{height - 62}" width="12" height="12" fill="{bColor}" rx="2"/><text x="{plotX + 186}" y="{height - 52}">项目B</text>
  <text x="{plotX}" y="{height - 28}" font-size="11" fill="#64748b">1920×1080，2026-12-03 判定批；柱顶为单次耗时（ms），y 轴为相对同批最快倍数，1.00× 为最快；超 4× 的柱按 4× 截断并标实际倍数。</text>
</g>
""";

        var svg = $"""
<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {width} {height}" width="{width}" height="{height}" role="img" aria-label="imgcs 与两个对照实现的单图耗时对比">
<rect width="{width}" height="{height}" fill="#ffffff"/>
{axis}
{bars}
{xLabels}
{legend}
</svg>

""";
        var directory = Path.GetDirectoryName(outPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        Tool.WriteText(outPath, svg);
        Console.WriteLine($"已生成 {outPath}（{chart.Length} 组三柱）");
        return Tool.Ok;
    }

    private static string Ms(double value) => value >= 10 ? Tool.Fixed(value, 1) : Tool.Fixed(value, 2);

    private static string Escape(string value) =>
        value.Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal);
}
