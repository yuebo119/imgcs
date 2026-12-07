// 性能对比报告模板（2026-11-21 项目负责人裁决：保持此显示形态，后续批次沿用本脚本再生）。
// 形态：三柱（imgcs 真名 + 项目A/项目B 代称，映射只在顶部一处），以同批最快为基准倍数；
// 柱顶毫秒+倍数双行标签、文档基线灰虚线、纯色柱弹性占满、编码键柱下体积、悬浮明细、
// 不支持格式不画空槽（两柱段排最右）、面板 3/4 三尺寸、面板 5 观察矩阵。
// 同时导出三份 CSV 数据表（comparison-*.csv，UTF-8 BOM 便于 Excel）。
// 顶部映射仅此一处：项目A = Sdcb.SimdCodecs 2.1.0；项目B = ImageSharp 3.1.12。
// 主面板数据源：matrix3 三侧判定批（from-streams）；小尺寸面板为 imgcs 对项目B 双侧（项目A 无小尺寸批）。
// 生成后内嵌自检：柱数与抽值核对。
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

internal static class ReportChart
{
    private const string CImgcs = "#3b82f6";
    private const string CA = "#22c55e";
    private const string CB = "#f59e0b";

    // 文档基线（bench/baselines/baseline-2026-11-19.md 基线中位 ms，静态批；null = 基线无该键数据）
    private static readonly Dictionary<string, double?> Baseline = new(StringComparer.Ordinal)
    {
        ["JPEG-baseline:dec"] = 10.42,
        ["JPEG-progressive:dec"] = null,
        ["JPEG-baseline-444:dec"] = 24.29,
        ["PNG-noninterlaced:dec"] = 22.97,
        ["PNG-adam7:dec"] = 23.73,
        ["GIF:dec"] = 2.01,
        ["BMP:dec"] = 0.97,
        ["TIFF-strips:dec"] = 0.68,
        ["TIFF-deflate:dec"] = 2.62,
        ["TIFF-lzw:dec"] = 71.84,
        ["TIFF-packbits:dec"] = 18.75,
        ["WebP-lossless:dec"] = 48.93,
        ["WebP-lossy:dec"] = 103.31,
        ["QOI:dec"] = 5.33,
        ["TGA:dec"] = 0.32,
        ["TGA-rle:dec"] = 5.92,
        ["PBM:dec"] = 0.18,
        ["PBM-ascii:dec"] = 62.70,
        ["JPEG-baseline:enc"] = 8.08,
        ["JPEG-baseline-444:enc"] = 43.64,
        ["PNG:enc"] = 79.15,
        ["GIF:enc"] = 14.75,
        ["BMP:enc"] = 4.66,
        ["TIFF-none:enc"] = 0.25,
        ["TIFF-deflate:enc"] = 136.37,
        ["WebP-lossless:enc"] = 535.74,
        ["QOI:enc"] = 6.40,
        ["TGA:enc"] = 4.75,
        ["TGA-type2:enc"] = 0.36,
        ["PBM:enc"] = 0.27,
    };

    private static readonly string[] Order = ["JPEG", "PNG", "GIF", "WebP", "BMP", "TIFF", "TGA", "PBM", "QOI"];

    private static readonly Dictionary<string, string> ShortNames = new(StringComparer.Ordinal)
    {
        ["JPEG-baseline"] = "JPEG-base",
        ["JPEG-progressive"] = "JPEG-prog",
        ["JPEG-baseline-444"] = "JPEG-444",
        ["PNG-noninterlaced"] = "PNG-nonint",
        ["PNG-adam7"] = "PNG-adam7",
        ["TIFF-deflate"] = "TIFF-defl",
        ["TIFF-packbits"] = "TIFF-pbits",
        ["TIFF-strips"] = "TIFF-strips",
        ["WebP-lossless"] = "WebP-ll",
        ["PBM-ascii"] = "PBM-ascii",
        ["TGA-type2"] = "TGA-type2",
    };

    private static readonly (double V, int R, int G, int B)[] Stops =
    [
        (0, 0x16, 0xa3, 0x4a),
        (1, 0xe0, 0xb0, 0x30),
        (2, 0xf9, 0x71, 0x16),
        (3, 0xdc, 0x26, 0x26),
    ];

    private sealed record Batch(JsonNode Root)
    {
        public JsonArray Keys => (JsonArray)Root["keys"]!;
    }

    public static int Run(string[] args)
    {
        string? ArgOf(string name)
        {
            var index = Array.IndexOf(args, "--" + name);
            return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
        }

        var mainPath = ArgOf("main") ?? "bench/results/matrix3-1920x1080-20261121-201343.json"; // 三侧判定批（31 键）
        var data = new (string Size, string Path)[]
        {
            ("256x256", ArgOf("size256") ?? "bench/results/matrix-quick-256x256-20261121-201431.json"),
            ("64x64", ArgOf("size64") ?? "bench/results/matrix-quick-64x64-20261121-201445.json"),
        };
        // 三尺寸列的取数源（2026-11-21 砍重复批）：1920 列直接用主批 ours/ref（键集与双侧批相同），不再单独跑 1920 双侧批
        var sizeCols = new List<string> { "1920x1080" };
        sizeCols.AddRange(data.Select(entry => entry.Size));
        // 2026-12-06：原默认外部批随发布前审计移出仓库，改指最新入库批（调用方可显式覆盖）。
        var externalPath = ArgOf("external") ?? "bench/results/external-20261203-175524.json";
        var dateTag = ArgOf("date") ?? "2026-11-21";
        var outPath = ArgOf("out") ?? $"bench/reports/matrix-allsizes-{dateTag}.html";

        var main = new Batch(Load(mainPath));
        var batches = data.ToDictionary(entry => entry.Size, entry => new Batch(Load(entry.Path)), StringComparer.Ordinal);
        var external = new Batch(Load(externalPath));
        List<JsonNode> KeysFor(string size) => (size == "1920x1080" ? main.Keys : batches[size].Keys)
            .Select(node => node!)
            .ToList();

        // ---- 线性色阶（观察矩阵用） ----
        string ColorOf(double ratio)
        {
            var v = Math.Max(0, Math.Min(3, ratio));
            for (var i = 0; i < Stops.Length - 1; i++)
            {
                var (a, b) = (Stops[i], Stops[i + 1]);
                if (v >= a.V && v <= b.V)
                {
                    var t = (v - a.V) / (b.V - a.V);
                    int Mix(int x, int y) => (int)Math.Round(x + (y - x) * t);
                    return $"rgb({Mix(a.R, b.R)},{Mix(a.G, b.G)},{Mix(a.B, b.B)})";
                }
            }

            return "rgb(220,38,38)";
        }

        // ---- 三柱：y = 相对同批最快（imgcs/项目A/项目B 三者最小值）的倍数，最快者 = 1.00 ----
        // y 上限取 imgcs 视角的最大落后倍数（对照侧个别极慢值会拉爆尺度，超出截断并在柱顶标注实际倍数）
        var yMax = (int)Math.Ceiling(main.Keys
            .Select(key => key!)
            .Max(key =>
            {
                var times = new List<double> { D(key, "oursMs"), D(key, "refMs") };
                if (DN(key, "sdcbMs") is { } sdcb)
                {
                    times.Add(sdcb);
                }

                return D(key, "oursMs") / times.Min();
            }));
        double HPct(double v) => Math.Min(v, yMax) / yMax * 100;
        bool Clipped(double v) => v > yMax;
        string F2Text(double x) => x >= 10 ? Tool.Fixed(x, 1) : Tool.Fixed(x, 2);
        string ShortName(string name) => ShortNames.TryGetValue(name, out var shortName) ? shortName : name;

        string BarPanel(List<JsonNode> rows, string title, string cls = "")
        {
            // 按格式分组包装（交替底色 + 格式标签）；有"项目A 不支持"键的段（两柱）排最右，三柱段在前
            var byFormat = Order
                .Select(format => (Format: format, Keys: rows.Where(key => key["format"]!.GetValue<string>() == format).ToList()))
                .Where(group => group.Keys.Count > 0)
                .OrderBy(group => group.Keys.Any(key => DN(key, "sdcbMs") is null) ? 1 : 0)
                .ToList();
            var fmtSections = new StringBuilder();
            for (var gi = 0; gi < byFormat.Count; gi++)
            {
                var group = byFormat[gi];
                var inner = new StringBuilder();
                foreach (var key in group.Keys)
                {
                    var name = key["key"]!.GetValue<string>().Split('@')[0];
                    var oursMs = D(key, "oursMs");
                    var refMs = D(key, "refMs");
                    var sdcbMs = DN(key, "sdcbMs");
                    var times = new List<double> { oursMs, refMs };
                    if (sdcbMs is { } sdcbValue)
                    {
                        times.Add(sdcbValue);
                    }

                    var fastest = times.Min();
                    var ours = oursMs / fastest;
                    var reference = refMs / fastest;
                    double? sdcb = sdcbMs is { } value ? value / fastest : null;
                    string Fast(double v) => Math.Abs(v - 1) < 1e-9 ? "fast" : "";
                    var op = key["op"]!.GetValue<string>();
                    var bl = Baseline.TryGetValue(name + ":" + op, out var baseline) ? baseline : null;
                    // 悬浮明细（全键对照，三柱与键名共用；&#10; 为 title 换行）
                    var detailParts = new List<string>
                    {
                        $"{name} {(op == "dec" ? "解码" : "编码")} @1920×1080（五形态 worst-of-5）",
                        $"imgcs：{F2Text(oursMs)}ms（最快者 {F2Text(ours)}x{(Fast(ours) == "fast" ? "，三者最快" : "")}）",
                        sdcb is not null
                            ? $"项目A：{F2Text(sdcbMs!.Value)}ms（最快者 {F2Text(sdcb.Value)}x{(Fast(sdcb.Value) == "fast" ? "，三者最快" : "")}）"
                            : "项目A：不支持该格式",
                        $"项目B：{F2Text(refMs)}ms（最快者 {F2Text(reference)}x{(Fast(reference) == "fast" ? "，三者最快" : "")}）",
                        bl is not null ? $"文档基线：{F2Text(bl.Value)}ms（静态批，量级参考）" : "文档基线：无该键数据",
                    };
                    if (op == "enc" && LN(key, "oursBytes") is { } oursBytes)
                    {
                        detailParts.Add($"产物体积：imgcs {HumanBytes(oursBytes)} / 项目B {HumanBytes(LN(key, "refBytes") ?? 0)}（比 {F2Text(oursBytes / (double)(LN(key, "refBytes") ?? 0))}x）");
                    }

                    var detail = string.Join("&#10;", detailParts);
                    // 基线虚线：基线 ms 换算到倍数坐标系；无基线数据则不画（悬浮明细仍有说明）
                    var blLine = "";
                    if (bl is not null)
                    {
                        var blRatio = bl.Value / fastest;
                        var over = Clipped(blRatio) ? " over" : "";
                        var y = HPct(blRatio);
                        blLine = $"<div class=\"bline{over}\" style=\"bottom:{Tool.Fixed(y, 2)}%\" title=\"{detail}\"></div><span class=\"blab{over}\" style=\"bottom:calc({Tool.Fixed(y, 2)}% + 2px)\" title=\"{detail}\">{F2Text(bl.Value)}ms</span>";
                    }

                    var sizeLine = op == "enc" && LN(key, "oursBytes") is { } sizeBytes
                        ? $"<div class=\"size\" title=\"{detail}\">{HumanBytes(sizeBytes)}</div>"
                        : "";
                    string Mul(double v, string mulCls) => $"<span class=\"mul {mulCls}\">{F2Text(v)}x</span>";
                    var oursCls = Fast(ours);
                    var oursText = F2Text(oursMs) + "ms";
                    string Scaled(double time, double multiple, string fastCls, string extra)
                    {
                        var clipped = Clipped(multiple);
                        var text = clipped ? F2Text(time) + "ms↑" : F2Text(time) + "ms";
                        var mulCls = fastCls + (clipped ? " clipm" : "");
                        var barCls = extra + (clipped ? " clip" : "");
                        return $"<div class=\"col\" title=\"{detail}\"><span class=\"val {fastCls}\">{text}</span>{Mul(multiple, mulCls)}<div class=\"bar {barCls}\" style=\"height:{Tool.Fixed(HPct(multiple), 2)}%\"></div></div>";
                    }

                    inner.Append("<div class=\"grp\">\n      <div class=\"cols\">\n        ");
                    inner.Append($"<div class=\"col\" title=\"{detail}\"><span class=\"val {oursCls}\">{oursText}</span>{Mul(ours, oursCls)}<div class=\"bar i\" style=\"height:{Tool.Fixed(HPct(ours), 2)}%\"></div></div>");
                    // 空插值在旧模板里保留一行空白（"        "），这里显式复刻，保证逐字节一致。
                    inner.Append("\n        ");
                    if (sdcb is not null)
                    {
                        inner.Append(Scaled(sdcbMs!.Value, sdcb.Value, Fast(sdcb.Value), "a"));
                    }

                    inner.Append("\n        ");
                    inner.Append(Scaled(refMs, reference, Fast(reference), "b"));
                    inner.Append("\n        ");
                    inner.Append(blLine);
                    inner.Append("\n      </div>\n      <div class=\"lbl\" title=\"").Append(detail).Append("\">").Append(ShortName(name)).Append("</div>\n      ");
                    inner.Append(sizeLine);
                    inner.Append("\n    </div>");
                }

                fmtSections.Append($"<div class=\"fmtgrp f{gi % 2}\" style=\"flex:{group.Keys.Count} 1 0\"><div class=\"fmtlbl\">{group.Format}</div><div class=\"fmtinner\">{inner}</div></div>");
            }

            var ticks = new StringBuilder();
            for (var t = 1; t <= yMax; t++)
            {
                ticks.Append($"<div class=\"tick\" style=\"bottom:{Tool.Fixed(HPct(t), 2)}%\"><span>{t}</span></div>");
            }

            return $"<h2>{title}</h2><div class=\"chart {cls}\"><div class=\"gridline\">{ticks}</div><div class=\"groups\">{fmtSections}</div></div>";
        }

        List<JsonNode> OrderedKeys(string op) =>
            Order.SelectMany(format => main.Keys.Select(key => key!).Where(key => key["format"]!.GetValue<string>() == format && key["op"]!.GetValue<string>() == op))
                .ToList();
        var panel1 = BarPanel(OrderedKeys("dec"), $"面板 1：解码 {OrderedKeys("dec").Count} 键 @1920×1080（柱高 = 相对同批最快的倍数，1.00 = 该键最快；项目A 不支持的键为空槽）", "p1");
        var panel2 = BarPanel(OrderedKeys("enc"), $"面板 2：编码 {OrderedKeys("enc").Count} 键 @1920×1080（同上）", "p1");

        // 面板 3/4：三尺寸（双侧：imgcs 对项目B；项目A 无小尺寸三侧批，标题注明）
        string SizePanel(string op)
        {
            var groups = new StringBuilder();
            foreach (var format in Order)
            {
                var cols = new StringBuilder();
                foreach (var size in sizeCols)
                {
                    var keys = KeysFor(size).Where(key => key["format"]!.GetValue<string>() == format && key["op"]!.GetValue<string>() == op).ToList();
                    if (keys.Count == 0)
                    {
                        cols.Append("<div class=\"col\"><span class=\"val\"></span><div class=\"bar none\"></div></div>");
                        continue;
                    }

                    var worst = keys.Max(key => Math.Max(D(key, "oursMs"), D(key, "refMs")) / Math.Min(D(key, "oursMs"), D(key, "refMs")));
                    var aFast = keys.All(key => D(key, "oursMs") <= D(key, "refMs")) ? "fast" : "";
                    // 超 yMax 的比值与主面板同语义：标签加 ↑、柱带 clip（柱高仍裁到顶，真实值看标签）
                    var wClip = Clipped(worst);
                    cols.Append($"<div class=\"col\"><span class=\"val {aFast}\">{F2Text(worst)}{(wClip ? "↑" : "")}</span><div class=\"bar i{(wClip ? " clip" : "")}\" style=\"height:{Tool.Fixed(HPct(worst), 2)}%\"></div></div>");
                }

                groups.Append($"<div class=\"grp\"><div class=\"cols\">{cols}</div><div class=\"lbl\">{format}</div></div>");
            }

            var ticks = new StringBuilder();
            for (var t = 1; t <= yMax; t++)
            {
                ticks.Append($"<div class=\"tick\" style=\"bottom:{Tool.Fixed(HPct(t), 2)}%\"><span>{t}</span></div>");
            }

            var sizeLabels = new StringBuilder("<span></span>");
            foreach (var size in sizeCols)
            {
                sizeLabels.Append($"<span>@{size}</span>");
            }

            return $"<div class=\"chart\"><div class=\"gridline\">{ticks}</div><div class=\"groups sizes\">{groups}</div>\n    <div class=\"sizelbl\">{sizeLabels}</div></div>";
        }

        // 面板 5：外部图观察矩阵（imgcs 对项目B）
        var figExt = new StringBuilder();
        foreach (var format in Order)
        {
            var cells = new StringBuilder();
            foreach (var op in new[] { "dec", "enc" })
            {
                var ratios = external.Keys
                    .Select(key => key!)
                    .Where(key => key["format"]!.GetValue<string>() == format && key["op"]!.GetValue<string>() == op)
                    .Select(key => D(key, "ratio"))
                    .OrderBy(value => value)
                    .ToList();
                cells.Append(ratios.Count > 0
                    ? $"<td class=\"cell\" style=\"background:{ColorOf(ratios[ratios.Count / 2])}\">{Tool.Fixed(ratios[ratios.Count / 2], 2)}</td>"
                    : "<td class=\"cell empty\"></td>");
                cells.Append(ratios.Count > 0
                    ? $"<td class=\"cell\" style=\"background:{ColorOf(ratios[^1])}\">{Tool.Fixed(ratios[^1], 2)}</td>"
                    : "<td class=\"cell empty\"></td>");
            }

            figExt.Append($"<tr><th class=\"rowh\">{format}</th>{cells}</tr>");
        }

        var mapping = $"""
<div class="mapping"><b>项目对照说明（仅此一处，图中一律用代称）</b>：<b>imgcs</b> = 本库（Release JIT）；
<b>项目A</b> = Sdcb.SimdCodecs 2.1.0；<b>项目B</b> = ImageSharp 3.1.12（两者均为 bench 树黑盒公开 API，版本锁定）。
项目A 不支持 TGA 家族（图内空槽）。</div>
""";
        var note = """
<p class="note">柱高 = 耗时 ÷ 同批最快实现耗时（倍数，线性刻度，1.00 基准线 = 该键最快者）；柱顶标注实际耗时（单位 ms，带 ↑ 为超出 y 上限截断）。
灰色虚线 = 文档基线（bench/baselines/baseline-2026-11-19.md 基线中位，静态批，与柱同为耗时换算到倍数坐标；跨日期非同轮，量级参考）。
编码键柱下绿色数字 = imgcs 产物体积（悬浮可见项目B 产物）。蓝柱 = imgcs，绿柱 = 项目A，橙柱 = 项目B。
主面板（1/2）数据源为三侧判定批（from-streams 同源输入）；面板 3/4 三尺寸为 imgcs 对项目B（项目A 无小尺寸批），@1920 列取自主批 ours/ref（同键集不重复测量），@256/@64 为小尺寸 quick 监视批。
五形态合成语料 worst-of-5。数据真源见页脚。</p>
""";
        var legend = $"""
<div class="legend"><span><span class="sw" style="background:{CImgcs}"></span>imgcs（本库）</span>
<span><span class="sw" style="background:{CA}"></span>项目A</span>
<span><span class="sw" style="background:{CB}"></span>项目B</span>
<span><span class="sw" style="background:repeating-linear-gradient(90deg,#8a929c 0 6px,transparent 6px 10px)"></span>文档基线（bench/baselines 静态批基线中位，跨日期量级参考）</span></div>
""";

        var mainName = FileName(mainPath);
        var dataNames = string.Join("、", data.Select(entry => FileName(entry.Path)));
        var footer = $"<p class=\"note\">数据真源：{mainName}（含三尺寸面板 @1920 列）、{dataNames}、{FileName(externalPath)}。可再生：dotnet tools/scripts/report-chart.cs --main {mainPath} --size256 {data[0].Path} --size64 {data[1].Path} --external {externalPath} --date {dateTag}。</p>";

        var html = $$"""
<!DOCTYPE html>
<html lang="zh"><head><meta charset="utf-8">
<title>imgcs 性能对比 {{dateTag}}（三柱，最快基准）</title>
<style>
{{Css}}
</style></head><body>
<h1>imgcs 性能对比 <span class="accent" style="color:#2563eb">·</span> {{dateTag}} 判定批 <span style="font-size:14px;color:#64748b;font-weight:400">三柱对比，以同批最快为基准</span></h1>
{{mapping}}
{{note}}
{{legend}}

{{panel1}}
{{panel2}}
<h2>面板 3：每格式最差倍数 × 三尺寸（解码；imgcs 对项目B，每格式三柱 = @1920 / @256 / @64）</h2>
{{SizePanel("dec")}}
<h2>面板 4：每格式最差倍数 × 三尺寸（编码；imgcs 对项目B）</h2>
{{SizePanel("enc")}}
<h2>面板 5：真实图观察口径（imgcs 对项目B 同批比值，GB82/GB82-SC 35 张 CC0；观察不进判定）</h2>
<table>
<tr><th class="colh">格式</th><th class="colh">dec 中位</th><th class="colh">dec 最差</th><th class="colh">enc 中位</th><th class="colh">enc 最差</th></tr>
{{figExt}}
</table>
{{footer}}
</body></html>

""";
        Tool.WriteText(outPath, html);

        // ---- CSV 数据表导出（UTF-8 BOM，Excel 直接打开） ----
        void WriteCsv(string file, string[] header, List<string[]> rows)
        {
            var body = string.Join("\r\n", new[] { string.Join(",", header) }.Concat(rows.Select(row => string.Join(",", row.Select(CsvEscape)))));
            Tool.WriteText(Path.Combine("bench/reports", file), "\uFEFF" + body + "\r\n");
        }

        // 主表：@1920 逐键三侧（数据源 matrix3 判定批）
        var mainRows = new List<string[]>();
        foreach (var format in Order)
        {
            foreach (var key in main.Keys.Select(node => node!).Where(key => key["format"]!.GetValue<string>() == format))
            {
                var name = key["key"]!.GetValue<string>().Split('@')[0];
                var oursMs = D(key, "oursMs");
                var refMs = D(key, "refMs");
                var sdcbMs = DN(key, "sdcbMs");
                var times = new List<double> { oursMs, refMs };
                if (sdcbMs is { } sdcbValue)
                {
                    times.Add(sdcbValue);
                }

                var fastest = times.Min();
                var fastestWho = sdcbMs == fastest ? "项目A" : refMs == fastest ? "项目B" : "imgcs";
                var oursBytes = LN(key, "oursBytes");
                var refBytes = LN(key, "refBytes");
                mainRows.Add(
                [
                    format,
                    name,
                    key["op"]!.GetValue<string>(),
                    Tool.Fixed(oursMs, 4),
                    sdcbMs is { } sdcb ? Tool.Fixed(sdcb, 4) : "",
                    Tool.Fixed(refMs, 4),
                    fastestWho,
                    Tool.Fixed(oursMs / fastest, 4) + "x",
                    Tool.Fixed(oursMs / refMs, 4),
                    oursBytes?.ToString(CultureInfo.InvariantCulture) ?? "",
                    refBytes?.ToString(CultureInfo.InvariantCulture) ?? "",
                    oursBytes is not null && refBytes is not null ? Tool.Fixed(oursBytes.Value / (double)refBytes!.Value, 4) : "",
                    Baseline.TryGetValue(name + ":" + key["op"]!.GetValue<string>(), out var bl) && bl is not null ? bl.Value.ToString(CultureInfo.InvariantCulture) : "",
                ]);
            }
        }

        WriteCsv(
            $"comparison-1920-{dateTag}.csv",
            ["格式", "基准键", "操作", "imgcs_ms", "项目A_ms", "项目B_ms", "同批最快", "imgcs对最快", "imgcs对项目B", "imgcs产物B", "项目B产物B", "体积比", "文档基线ms"],
            mainRows);

        // 三尺寸表：imgcs 对项目B 逐键（1920 列取自主批，256/64 为双侧判定批）
        var sizeRows = new List<string[]>();
        foreach (var size in sizeCols)
        {
            foreach (var format in Order)
            {
                foreach (var key in KeysFor(size).Where(key => key["format"]!.GetValue<string>() == format))
                {
                    sizeRows.Add(
                    [
                        size,
                        format,
                        key["key"]!.GetValue<string>().Split('@')[0],
                        key["op"]!.GetValue<string>(),
                        Tool.Fixed(D(key, "oursMs"), 4),
                        Tool.Fixed(D(key, "refMs"), 4),
                        Tool.Fixed(D(key, "oursMs") / D(key, "refMs"), 4),
                    ]);
                }
            }
        }

        WriteCsv(
            $"comparison-sizes-{dateTag}.csv",
            ["尺寸", "格式", "基准键", "操作", "imgcs_ms", "项目B_ms", "imgcs对项目B"],
            sizeRows);

        // 观察表：真实图逐图（GB82/GB82-SC）
        var externalRows = external.Keys.Select(key => key!).Select(key => new[]
        {
            key["dataset"]!.GetValue<string>(),
            key["file"]!.GetValue<string>(),
            key["size"]!.GetValue<string>(),
            key["format"]!.GetValue<string>(),
            key["op"]!.GetValue<string>(),
            Tool.Fixed(D(key, "oursMs"), 4),
            Tool.Fixed(D(key, "refMs"), 4),
            Tool.Fixed(D(key, "ratio"), 4),
        }).ToList();
        WriteCsv(
            $"comparison-external-{dateTag}.csv",
            ["数据集", "文件", "图像尺寸", "格式", "操作", "imgcs_ms", "项目B_ms", "imgcs对项目B"],
            externalRows);

        // ---- Markdown 数据表（回复/文档直接可用，格式与 CSV 主表同口径） ----
        string Ratio(double v) => F2Text(v) + "x";
        string Ms2(double v) => Tool.Fixed(v, 2);
        string MdRow(JsonNode key)
        {
            var name = key["key"]!.GetValue<string>().Split('@')[0];
            var oursMs = D(key, "oursMs");
            var refMs = D(key, "refMs");
            var sdcbMs = DN(key, "sdcbMs");
            var times = new List<double> { oursMs, refMs };
            if (sdcbMs is { } sdcbValue)
            {
                times.Add(sdcbValue);
            }

            var fastest = times.Min();
            var ours = Ratio(oursMs / fastest);
            var sizeCols = key["op"]!.GetValue<string>() == "enc" && LN(key, "oursBytes") is { } oursBytes
                ? $" {Ratio(oursBytes / (double)(LN(key, "refBytes") ?? 0))} |"
                : "";
            return $"| {key["format"]!.GetValue<string>()} | {name} | {Ms2(oursMs)} | {(sdcbMs is { } sdcb ? Ms2(sdcb) : "不支持")} | {Ms2(refMs)} | {(oursMs == fastest ? $"**{ours}**" : ours)} |{sizeCols}";
        }

        string MdTable(string op)
        {
            var keys = OrderedKeys(op);
            var hasSize = op == "enc";
            var head = $"| 格式 | 键 | imgcs ms | 项目A ms | 项目B ms | 对最快 |{(hasSize ? " 体积比 |" : "")}";
            var separator = $"|---|---|---:|---:|---:|---:|{(hasSize ? "---:|" : "")}";
            var lines = new List<string> { head, separator };
            lines.AddRange(keys.Select(MdRow));
            return string.Join('\n', lines);
        }

        var mdOut = string.Join(
            '\n',
            new[]
            {
                $"# 性能对比数据表（{dateTag} 判定批 @1920×1080）",
                "",
                "> 项目对照说明（仅此一处）：**imgcs** = 本库（Release JIT）；**项目A** = Sdcb.SimdCodecs 2.1.0；**项目B** = ImageSharp 3.1.12（bench 树黑盒公开 API，版本锁定）。项目A 不支持 TGA 家族。",
                "> 对最快 = imgcs ÷ 同批三者最快（1.00x = imgcs 最快，粗体）；体积比 = imgcs ÷ 项目B 产物。",
                "",
                $"## 解码 {main.Keys.Count(key => key!["op"]!.GetValue<string>() == "dec")} 键",
                "",
                MdTable("dec"),
                "",
                $"## 编码 {main.Keys.Count(key => key!["op"]!.GetValue<string>() == "enc")} 键",
                "",
                MdTable("enc"),
                "",
                $"数据真源：{mainName}；可再生：dotnet tools/scripts/report-chart.cs。",
            });
        var mdPath = $"bench/reports/comparison-tables-{dateTag}.md";
        Tool.WriteText(mdPath, mdOut);

        // ---- 自检：柱数 + 基线线数 + 抽值（毫秒值/基线值/体积） ----
        var failures = new List<string>();
        var barCount = CountOccurrences(html, "class=\"bar ");
        // 数据驱动：有项目A 数据的键三柱，无则两柱；面板 3/4 每格式固定 3 列 × 2 面板
        var barsFor = main.Keys.Select(key => key!).Sum(key => DN(key, "sdcbMs") is not null ? 3 : 2);
        var fmtInMain = main.Keys.Select(key => key!["format"]!.GetValue<string>()).Distinct(StringComparer.Ordinal).Count();
        var expectedBars = barsFor + fmtInMain * 3 * 2;
        if (barCount != expectedBars)
        {
            failures.Add($"柱数 {barCount} ≠ {expectedBars}");
        }

        var blCount = CountOccurrences(html, "class=\"bline");
        var expectedBl = Baseline.Values.Count(value => value is not null); // 29 键有基线
        if (blCount != expectedBl)
        {
            failures.Add($"基线线数 {blCount} ≠ {expectedBl}");
        }

        foreach (var key in new[] { "JPEG-baseline", "PNG-adam7", "GIF", "TIFF-deflate", "QOI", "WebP-lossless" })
        {
            foreach (var op in new[] { "dec", "enc" })
            {
                var row = main.Keys.Select(node => node!).FirstOrDefault(key2 =>
                    key2["key"]!.GetValue<string>().StartsWith(key + "@", StringComparison.Ordinal)
                    && key2["op"]!.GetValue<string>() == op);
                if (row is null)
                {
                    continue;
                }

                var oursMs = D(row, "oursMs");
                var refMs = D(row, "refMs");
                var sdcbMs = DN(row, "sdcbMs");
                var times = new List<double> { oursMs, refMs };
                if (sdcbMs is { } sdcbValue)
                {
                    times.Add(sdcbValue);
                }

                var fastest = times.Min();
                if (!html.Contains($">{F2Text(oursMs)}ms<", StringComparison.Ordinal))
                {
                    failures.Add($"抽值失败 {key}/{op}：缺 imgcs {F2Text(oursMs)}ms");
                }

                if (!html.Contains($">{F2Text(oursMs / fastest)}x<", StringComparison.Ordinal))
                {
                    failures.Add($"倍数失败 {key}/{op}：缺 {F2Text(oursMs / fastest)}x");
                }

                if (Baseline.TryGetValue(key + ":" + op, out var bl) && bl is not null && !html.Contains($">{F2Text(bl.Value)}ms</span>", StringComparison.Ordinal))
                {
                    failures.Add($"基线值失败 {key}/{op}：缺 {F2Text(bl.Value)}ms");
                }

                if (!html.Contains($"{key} {(op == "dec" ? "解码" : "编码")} @1920×1080", StringComparison.Ordinal))
                {
                    failures.Add($"悬浮明细失败 {key}/{op}");
                }
            }
        }

        foreach (var key in new[] { "WebP-lossless", "QOI", "GIF" })
        {
            var row = main.Keys.Select(node => node!).FirstOrDefault(key2 =>
                key2["key"]!.GetValue<string>().StartsWith(key + "@", StringComparison.Ordinal)
                && key2["op"]!.GetValue<string>() == "enc");
            if (row is null || LN(row, "oursBytes") is not { } oursBytes)
            {
                failures.Add($"体积缺失 {key}：批数据无 oursBytes");
                continue;
            }

            var humanBytes = HumanBytes(oursBytes);
            if (!html.Contains($">{humanBytes}<", StringComparison.Ordinal))
            {
                failures.Add($"体积缺失 {key}：{humanBytes}");
            }
        }

        Console.WriteLine(failures.Count == 0
            ? $"自检 PASS：柱数 {barCount}、基线线 {blCount}、抽值全对、y 上限 {yMax}。已写入 {outPath}、{mdPath} 与 3 份 comparison-*.csv"
            : "自检 FAIL：\n" + string.Join('\n', failures));
        return failures.Count == 0 ? Tool.Ok : Tool.Fail;
    }

    private static JsonNode Load(string file) =>
        JsonNode.Parse(Tool.ReadText(file).TrimStart('\uFEFF')) ?? throw new InvalidOperationException($"无法解析 {file}");

    private static double D(JsonNode node, string name) => node[name]!.GetValue<double>();

    private static double? DN(JsonNode node, string name) =>
        node[name] is JsonNode value ? value.GetValue<double>() : null;

    private static long? LN(JsonNode node, string name) =>
        node[name] is JsonNode value ? value.GetValue<long>() : null;

    // 体积人类可读（10KB 形态；二进制 KB 但按习惯写 KB）
    private static string HumanBytes(long n) =>
        n >= 1048576
            ? Tool.Fixed(n / 1048576.0, 2) + "MB"
            : n >= 1024 ? Tool.Fixed(n / 1024.0, 1) + "KB" : n + "B";

    private static string FileName(string path) => path.Split('/', '\\')[^1];

    private static string CsvEscape(string value) =>
        value.Contains('"') || value.Contains(',') || value.Contains('\n')
            ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""
            : value;

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }

    private const string Css = $$"""
  body { font-family: "Segoe UI", "Microsoft YaHei", sans-serif; margin: 0; padding: 28px 32px 44px; color: #1f2937;
    background: linear-gradient(180deg, #eef2f7 0%, #f8fafc 260px); }
  h1 { font-size: 22px; margin: 0 0 4px; letter-spacing: .2px; }
  h2 { font-size: 15px; margin: 32px 0 10px; padding-left: 10px; border-left: 4px solid #2563eb; color: #0f172a; }
  .mapping { background: #fff; border: 1px solid #e2e8f0; border-left: 4px solid #2563eb; border-radius: 10px;
    padding: 11px 16px; font-size: 14px; margin: 14px 0 8px; box-shadow: 0 1px 3px rgb(15 23 42 / .07); }
  .note { color: #64748b; font-size: 12.5px; margin: 6px 0 12px; line-height: 1.65; max-width: 1120px; }
  .legend { display: inline-flex; gap: 14px; font-size: 13px; margin: 4px 0 12px; align-items: center; flex-wrap: wrap;
    background: #fff; border: 1px solid #e2e8f0; border-radius: 999px; padding: 7px 18px; box-shadow: 0 1px 3px rgb(15 23 42 / .07); }
  .sw { display: inline-block; width: 12px; height: 12px; border-radius: 3px; margin-right: 5px; vertical-align: -1px; }
  .chart { position: relative; background: #fff; border: 1px solid #e2e8f0; border-radius: 12px;
    padding: 16px 18px 8px; overflow-x: auto; box-shadow: 0 1px 5px rgb(15 23 42 / .08); }
  .groups { display: flex; align-items: flex-end; height: 330px; position: relative; z-index: 1; padding: 0 20px 0 40px; }
  .chart.p1 .groups { padding: 0 14px 0 38px; }
  .fmtgrp { display: flex; flex-direction: column; height: 100%; flex: 1 1 0; min-width: 0; }
  .fmtgrp.f0 { background: linear-gradient(180deg, rgb(241 245 249 / .75), rgb(241 245 249 / .3)); border-radius: 8px; }
  .fmtgrp:last-child { margin-right: 2px; }
  .fmtlbl { font-size: 10px; font-weight: 700; color: #94a3b8; letter-spacing: .1em; text-align: center; padding: 3px 0 5px; }
  .fmtinner { display: flex; align-items: flex-end; gap: 0; padding: 0 5px; height: calc(100% - 20px); }
  .grp { display: flex; flex-direction: column; align-items: center; flex: 1 1 0; min-width: 0; height: 100%; justify-content: flex-end; }
  .grp:hover .bar { filter: brightness(1.15) saturate(1.12); }
  .grp:hover .lbl { color: #0f172a; font-weight: 600; }
  .cols { display: flex; gap: 5px; align-items: flex-end; height: calc(100% - 40px); position: relative; }
  .bline { position: absolute; left: -6px; right: -6px; border-top: 2px dashed #94a3b8; z-index: 2; }
  .bline:hover { border-top-color: #334155; }
  .blab { position: absolute; left: 50%; transform: translateX(-50%); font-size: 9px; color: #64748b; white-space: nowrap; z-index: 2; }
  .blab.over { color: #94a3b8; font-style: italic; }
  .size { font-size: 10px; color: #059669; margin-top: 1px; font-variant-numeric: tabular-nums; }
  .col { display: flex; flex-direction: column; align-items: center; justify-content: flex-end; height: 100%; width: 30px; }
  .bar { width: 100%; border-radius: 4px 4px 2px 2px; min-height: 3px; transition: filter .12s ease; }
  .bar.i { background: {{CImgcs}}; }
  .bar.a { background: {{CA}}; }
  .bar.b { background: {{CB}}; }
  .bar.none { background: transparent; }
  .bar.clip { box-shadow: inset 0 3px 0 #ffffffaa; }
  .val { font-size: 10px; color: #334155; margin-bottom: 0; font-variant-numeric: tabular-nums; white-space: nowrap; }
  .val.fast { font-weight: 700; color: #0f172a; }
  .mul { font-size: 9px; color: #94a3b8; margin-bottom: 3px; white-space: nowrap; }
  .mul.fast { color: #0f172a; font-weight: 700; }
  .mul.clipm { font-style: italic; }
  .lbl { font-size: 11.5px; margin-top: 5px; color: #475569; white-space: nowrap; transition: color .12s; }
  .gridline { position: absolute; inset: 16px 20px 48px 40px; z-index: 0; }
  .chart.p1 .gridline { inset: 16px 14px 48px 38px; }
  .tick { position: absolute; left: 0; right: 0; border-top: 1px solid #eef2f7; font-size: 10px; color: #94a3b8; }
  .tick span { position: absolute; left: 2px; top: -13px; }
  .groups.sizes { gap: 0; }
  .groups.sizes .grp { flex: 1 1 0; min-width: 0; }
  /* 面板 1 紧凑档：18 键面向窄屏一屏显示；ms 标签斜排防重叠 */
  .chart.p1 .col { width: 24px; }
  .chart.p1 .cols { gap: 2px; }
  .chart.p1 .lbl { font-size: 10.5px; }
  .chart.p1 .val { font-size: 8.5px; transform: rotate(-44deg) translateY(-3px); transform-origin: 50% 100%; margin-bottom: 0; }
  .chart.p1 .mul { font-size: 8px; margin-top: 2px; }
  .sizelbl { display: flex; font-size: 11px; color: #64748b; margin-top: 2px; padding: 0 20px 0 40px; }
  .sizelbl span { flex: 1 1 0; text-align: center; }
  table { border-collapse: separate; border-spacing: 0; margin-top: 4px; background: #fff;
    border: 1px solid #e2e8f0; border-radius: 10px; overflow: hidden; box-shadow: 0 1px 5px rgb(15 23 42 / .08); }
  th, td.cell { border-bottom: 1px solid #f1f5f9; padding: 6px 12px; text-align: center; font-size: 13px; font-variant-numeric: tabular-nums; }
  th.rowh { background: #f8fafc; text-align: left; padding: 6px 16px; font-weight: 600; }
  th.colh { background: #f8fafc; font-weight: 600; color: #475569; }
  tr:last-child th, tr:last-child td { border-bottom: none; }
  td.cell.empty { background: #fafafa; }
  td.cell:hover { outline: 2px solid #93c5fd; outline-offset: -2px; }
""";
}
