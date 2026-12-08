// 公开 API 门禁：唯一标准签名、无 Obsolete、无旧重载与兼容命名。
// 精确符号匹配由 Release 构建的 PublicAPI 分析器负责；本脚本拦截已知旧表面与命名回归。
// 用法：dotnet tools/scripts/api-surface.cs --check
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

internal static class ApiSurface
{
    public const string BaselinePath = "tools/api-surface-baseline.json";

    // Shipped 与 Unshipped 都要读：发布前把全部 API 迁到 Shipped（任务 O-26），
    // 之后新增 API 又落在 Unshipped。只读其中一个会在迁移后误报缺符号。
    // G-3：三个公开程序集都要进基线。入口包之外的 Imaging 也暴露公开面，
    // 只读两份契约会给「改 Imaging 签名不触发门禁」留后门。
    private static readonly (string Name, string Shipped, string Unshipped)[] Assemblies =
    [
        ("facade", "src/ImgCs/PublicAPI.Shipped.txt", "src/ImgCs/PublicAPI.Unshipped.txt"),
        ("abstractions", "src/ImgCs.Abstractions/PublicAPI.Shipped.txt", "src/ImgCs.Abstractions/PublicAPI.Unshipped.txt"),
        ("imaging", "src/ImgCs.Imaging/PublicAPI.Shipped.txt", "src/ImgCs.Imaging/PublicAPI.Unshipped.txt"),
    ];

    private static readonly string[] Required =
    [
        "static ImgCs.ImageCodec.DetectFormat(",
        "static ImgCs.ImageCodec.GetMaxEncodedSize(int width, int height, ImgCs.ImageFormat format) -> int",
        "static ImgCs.ImageCodec.GetMaxEncodedSizeFloat(int width, int height, ImgCs.ImageFormat format) -> int",
        "static ImgCs.ImageCodec.TryReadInfo(",
        "static ImgCs.ImageCodec.TryDecodeInto(",
        "static ImgCs.ImageCodec.TryDecode(",
        "static ImgCs.ImageCodec.TryDecodeFloat(",
        "static ImgCs.ImageCodec.TryDecodeFloatInto(",
        "static ImgCs.ImageCodec.TryEncodeFloat(System.ReadOnlySpan<float> rgba, int width, int height, int sourceStride, in ImgCs.TiffFloatEncodeOptions options",
        "static ImgCs.ImageCodec.TryEncodeFloat(System.ReadOnlySpan<float> rgba, int width, int height, int sourceStride, in ImgCs.ExrEncodeOptions options",
        "static ImgCs.ImageCodec.TryDecodeStream(",
        .. new[] { "Jpeg", "Png", "Gif", "Bmp", "Tiff", "Tga", "Pbm", "Qoi", "Webp" }
            .Select(format => $"static ImgCs.ImageCodec.TryEncode{format}("),
    ];

    private static readonly string[] Forbidden =
    [
        "SupportedFormatCount",
        "IsDecodeSupported",
        "IsEncodeSupported",
        "GetDefaultOptions",
        "DecodeLimits",
        "DecodeContext",
        "ImgCs.ImageLimits",
        "ImgCs.EncodeOptions",
        "ImgCs.QoiEncodeOptions",
        "ImgCs.WebpEncodeOptions",
        "RestartInterval",
        "DeflateLevel",
        // 「.Effort」曾因 ADR-021 的旧表面清理列入禁用；ADR-035 决策 2 按 IR-18 新增
        // WebpLosslessEncodeOptions.Effort（三档枚举），禁令解除。
        "static ImgCs.ImageCodec.TryEncode(",
        // ADR-021：浮点入口统一为 Float 后缀，Stream 编码入口删除。
        "static ImgCs.ImageCodec.TryDecodeExr(",
        "static ImgCs.ImageCodec.TryDecodeExrInto(",
        "static ImgCs.ImageCodec.TryEncodeExr(",
        "static ImgCs.ImageCodec.TryDecodeTiffFloat(",
        "static ImgCs.ImageCodec.TryEncodeTiffFloat(",
        "static ImgCs.ImageCodec.GetMaxEncodedSizeTiffFloat(",
        "static ImgCs.ImageCodec.TryEncodeStream(",
    ];

    // 2026-12-02：System.IO.Stream 曾由 ADR-007 决策二列为放弃项，故此前在 forbidden 中。
    // ADR-019 重新引入解码侧流式入口（TryDecodeStream），禁令随之解除；
    // ADR-021 删除编码侧 TryEncodeStream。既有的 span 入口不得改成收 Stream。
    private static readonly string[] ForbiddenStreamOnSpanEntries =
    [
        "static ImgCs.ImageCodec.TryDecode(System.IO.Stream",
        "static ImgCs.ImageCodec.TryDecodeInto(System.IO.Stream",
        "static ImgCs.ImageCodec.TryReadInfo(System.IO.Stream",
    ];

    private static readonly HashSet<string> CodecEntryFiles = new(StringComparer.Ordinal)
    {
        "src/ImgCs.Codecs.Bmp/BmpCodec.cs",
        "src/ImgCs.Codecs.Gif/GifCodec.cs",
        "src/ImgCs.Codecs.Jpeg/JpegDecoder.cs",
        "src/ImgCs.Codecs.Jpeg/JpegEncoder.cs",
        "src/ImgCs.Codecs.Pbm/PbmCodec.cs",
        "src/ImgCs.Codecs.Png/PngEncoder.cs",
        "src/ImgCs.Codecs.Qoi/QoiCodec.cs",
        "src/ImgCs.Codecs.Tga/TgaCodec.cs",
        "src/ImgCs.Codecs.Tiff/TiffCodec.cs",
        "src/ImgCs.Codecs.Webp/WebpCodec.cs",
    };

    public static int Run(string[] args)
    {
        var checkOnly = args.Contains("--check");
        var writeBaseline = args.Contains("--write-baseline");

        var violations = new List<string>();
        var apiTexts = Assemblies
            .Select(assembly => (assembly.Name, Text: Tool.ReadText(assembly.Shipped) + "\n" + Tool.ReadText(assembly.Unshipped)))
            .ToList();
        var facadeApi = apiTexts[0].Text;
        var abstractionsApi = apiTexts[1].Text;
        var imagingApi = apiTexts[2].Text;

        foreach (var symbol in Required)
        {
            if (!facadeApi.Contains(symbol, StringComparison.Ordinal))
            {
                violations.Add($"PublicAPI 缺少标准符号：{symbol}");
            }
        }

        foreach (var symbol in Forbidden)
        {
            if (facadeApi.Contains(symbol, StringComparison.Ordinal)
                || abstractionsApi.Contains(symbol, StringComparison.Ordinal)
                || imagingApi.Contains(symbol, StringComparison.Ordinal))
            {
                violations.Add($"PublicAPI 含已删除符号：{symbol}");
            }
        }

        foreach (var symbol in ForbiddenStreamOnSpanEntries)
        {
            if (facadeApi.Contains(symbol, StringComparison.Ordinal))
            {
                violations.Add($"span 入口不得改成收 Stream：{symbol}");
            }
        }

        foreach (var file in Tool.WalkCs("src"))
        {
            var source = Tool.ReadText(file);
            var displayPath = Tool.Rel(file);
            var lines = source.Replace("\r\n", "\n").Split('\n');
            for (var index = 0; index < lines.Length; index++)
            {
                var line = lines[index];
                if (Regex.IsMatch(line, @"\[Obsolete(?:\s|\()"))
                {
                    violations.Add($"{displayPath}:{index + 1}: 公开 API 不得标记 Obsolete");
                }

                if (Regex.IsMatch(line, @"\bpublic\s+[^;=]*\b(?:Legacy|Compatibility)[A-Za-z0-9_]*\b"))
                {
                    violations.Add($"{displayPath}:{index + 1}: 公开 API 不得使用兼容命名");
                }

                if (Regex.IsMatch(line, @"\b(?:class|struct)\s+ImageLimits\b"))
                {
                    violations.Add($"{displayPath}:{index + 1}: ImageLimits 类型已内联，不得恢复");
                }
            }

            if (CodecEntryFiles.Contains(displayPath))
            {
                var oldEntry = Regex.Match(source, @"\bstatic\s+bool\s+TryEncode\s*\(\s*ReadOnlySpan\s*<\s*byte\s*>");
                if (oldEntry.Success)
                {
                    var line = source[..oldEntry.Index].Replace("\r\n", "\n").Split('\n').Length;
                    violations.Add($"{displayPath}:{line}: Codec 不得保留标量参数编码入口");
                }
            }
        }

        // 整表哈希基线：删任一 Shipped 行即红（G-3）。合法 API 变更必须显式跑
        // --write-baseline 并提交基线，形成审计 trail。
        var hashes = apiTexts.ToDictionary(
            entry => entry.Name,
            entry => Tool.Sha256Hex(entry.Text.TrimEnd()),
            StringComparer.Ordinal);

        if (writeBaseline)
        {
            if (violations.Count > 0)
            {
                Console.Error.WriteLine("api-surface: 存在违规，拒绝写基线");
                foreach (var violation in violations)
                {
                    Console.Error.WriteLine($"  {violation}");
                }

                return Tool.Fail;
            }

            var baseline = new JsonObject
            {
                ["_readme"] = "公开 API 整表哈希基线（G-3）。改 API 必须重新生成并单独提交。",
                ["facade"] = hashes["facade"],
                ["abstractions"] = hashes["abstractions"],
                ["imaging"] = hashes["imaging"],
            };
            Tool.WriteText(BaselinePath, Tool.ToJson(baseline) + "\n");
            Console.Error.WriteLine($"api-surface: 已写入 {BaselinePath}");
            return Tool.Ok;
        }

        if (!File.Exists(BaselinePath))
        {
            violations.Add($"缺少 {BaselinePath}，先运行 dotnet tools/scripts/api-surface.cs --write-baseline");
        }
        else
        {
            var baseline = JsonNode.Parse(Tool.ReadText(BaselinePath).TrimStart('\uFEFF'));
            foreach (var (assembly, hash) in hashes)
            {
                var recorded = baseline?[assembly]?.GetValue<string>();
                if (recorded != hash)
                {
                    violations.Add($"PublicAPI 表已变更（{assembly}）：删行或改符号都会触发；合法变更请跑 --write-baseline 并提交基线");
                }
            }
        }

        if (violations.Count > 0)
        {
            Console.Error.WriteLine("api-surface: FAIL");
            foreach (var violation in violations)
            {
                Console.Error.WriteLine($"  {violation}");
            }

            return Tool.Fail;
        }

        Console.Error.WriteLine($"api-surface: PASS（{(checkOnly ? "--check" : "默认")}，三程序集标准 API 完整、无旧表面、整表哈希一致）");
        return Tool.Ok;
    }
}
