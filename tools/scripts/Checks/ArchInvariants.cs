// 架构不变量门禁（2026-12-02，批 2 加固 2026-12-06）。
// 补齐 format / kernel / diagnostic / api 四类门禁之外的空缺：查「架构形态」本身是否退化。
// 用法：
//   dotnet tools/scripts/arch-invariants.cs              报告模式
//   dotnet tools/scripts/arch-invariants.cs --write-baseline  生成基线（只许收紧，见下）
//   dotnet tools/scripts/arch-invariants.cs --check      门禁模式（违规 exit 1）
//
// 基线只许收敛（G-6）：写基线前与旧基线比较，删字段、改字段类型、改入口签名一律拒绝写入；
// 新增字段允许（字段只增不改）。要改类型必须手工编辑基线并在提交信息里带 api-baseline: 前缀。
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

internal static class ArchInvariants
{
    public const string SrcRoot = "src";
    public const string BaselinePath = "tools/arch-invariants-baseline.json";

    // 容器格式（图标）不实现通用 RGBA8 解码入口，走门面 TryDecodeIcon。白名单必须带理由。
    private static readonly Dictionary<string, string> CodecEntryExempt = new(StringComparer.Ordinal)
    {
        ["ImgCs.Codecs.Icon"] = "容器格式：多尺寸条目由门面 TryDecodeIcon 分派，无单一 RGBA8 入口",
    };

    private static readonly string[] OptionFiles =
    [
        "src/ImgCs.Abstractions/DecodeOptions.cs",
        "src/ImgCs.Abstractions/EncodeOptions.cs",
        "src/ImgCs.Imaging/ImagingTypes.cs",
        "src/ImgCs.Imaging/ImagingFilterTypes.cs",
        "src/ImgCs.Imaging/TransformOptions.cs",
        "src/ImgCs.Imaging/QuantizeTypes.cs",
    ];

    // 白名单：每条都必须写明为什么 init 无法或不应校验。
    private static readonly Dictionary<string, string> GuardExemptProperties = new(StringComparer.Ordinal)
    {
        ["PixelFormat"] = "前向兼容：未定义值由入口返回 UnsupportedFeature（architecture §12 例外）",
        ["HotspotX"] = "跨字段约束：依赖图像宽高，入口校验",
        ["HotspotY"] = "跨字段约束：依赖图像宽高，入口校验",
        ["M11"] = "跨字段约束：有限性与行列式，入口校验",
        ["M12"] = "跨字段约束：有限性与行列式，入口校验",
        ["M21"] = "跨字段约束：有限性与行列式，入口校验",
        ["M22"] = "跨字段约束：有限性与行列式，入口校验",
        ["OffsetX"] = "跨字段约束：有限性与行列式，入口校验",
        ["OffsetY"] = "跨字段约束：有限性与行列式，入口校验",
        ["Metadata"] = "任意字节块快照（ADR-035 IR-02）：无值域；空快照即默认值，策略由 MetadataPolicy 的枚举校验承担",
        ["CancellationToken"] = "非值域令牌（ADR-035 IR-21）：default 等价 None，任一令牌合法",
    };

    private static readonly string[] PublicApiFiles =
    [
        "src/ImgCs/PublicAPI.Shipped.txt",
        "src/ImgCs/PublicAPI.Unshipped.txt",
    ];

    public static int Run(string[] args)
    {
        var checkOnly = args.Contains("--check");
        var writeBaseline = args.Contains("--write-baseline");

        var entries = CheckCodecEntries();
        var facadeProblems = CheckFacadeParams();
        var decodeRequestFields = ReadRequestFields("src/ImgCs.Core/DecodeRequest.cs", "DecodeRequest", "DecodeResult");
        var encodeRequestFields = ReadRequestFields("src/ImgCs.Core/EncodeRequest.cs", "EncodeRequest<TConfig>", "EncodeResult");
        var capability = CheckCapabilityCoverage();
        var dependencyProblems = CheckDependencyDirections().Concat(CheckOptionGuards()).ToList();
        var encodePairs = CheckEncodeBoundPairs();
        var facadeMethods = ReadFacadeMethods();
        var aot = CheckAotCoverage();

        if (writeBaseline)
        {
            var previous = File.Exists(BaselinePath)
                ? JsonNode.Parse(Tool.ReadText(BaselinePath).TrimStart('\uFEFF'))
                : null;
            var next = new JsonObject
            {
                ["_readme"] = "架构不变量基线（2026-12-02，批 2 加固）。字段只增不改：删除、改名或改类型即判违规；写基线自身也拒绝放宽。",
                ["codecEntrySignature"] = entries.Canonical,
                ["decodeRequestFields"] = ToJsonObject(decodeRequestFields),
                ["encodeRequestFields"] = ToJsonObject(encodeRequestFields),
                ["facadeMethods"] = ToJsonArray(facadeMethods),
            };
            var relaxations = BaselineRelaxations(previous, next);
            if (relaxations.Count > 0)
            {
                Console.Error.WriteLine("基线写入被拒绝（只许收紧，G-6）：");
                foreach (var relaxation in relaxations)
                {
                    Console.Error.WriteLine($"  {relaxation}");
                }

                return Tool.Fail;
            }

            Tool.WriteText(BaselinePath, Tool.ToJson(next) + "\n");
            Console.WriteLine($"已写入 {BaselinePath}（入口签名 1 种、DecodeRequest 字段 {decodeRequestFields.Count} 个、EncodeRequest 字段 {encodeRequestFields.Count} 个）");
            return Tool.Ok;
        }

        var baseline = File.Exists(BaselinePath)
            ? JsonNode.Parse(Tool.ReadText(BaselinePath).TrimStart('\uFEFF'))
            : null;
        if (baseline is null)
        {
            Console.Error.WriteLine($"缺少 {BaselinePath}，先运行 dotnet tools/scripts/arch-invariants.cs --write-baseline");
            return Tool.Fail;
        }

        var problems = new List<string>();
        problems.AddRange(entries.Problems);
        problems.AddRange(facadeProblems);
        problems.AddRange(capability.Problems);
        if (aot.Missing.Count > 0)
        {
            problems.Add($"AOT 探针未覆盖门面方法：{string.Join(", ", aot.Missing)}");
        }

        var baselineSignature = baseline["codecEntrySignature"]?.GetValue<string>();
        if (entries.Canonical != baselineSignature)
        {
            problems.Add($"入口签名已变更：基线 ({baselineSignature})，当前 ({entries.Canonical ?? "多种或不一致"})");
        }

        problems.AddRange(dependencyProblems);
        problems.AddRange(encodePairs.Problems);

        var baselineFacade = (baseline["facadeMethods"] as JsonArray)
            ?.Select(node => node?.GetValue<string>() ?? "")
            .Where(name => name.Length > 0)
            .ToHashSet(StringComparer.Ordinal) ?? new HashSet<string>(StringComparer.Ordinal);
        foreach (var method in baselineFacade)
        {
            if (!facadeMethods.Contains(method))
            {
                problems.Add($"门面方法被删除或改名：{method}（基线集合只增不减）");
            }
        }

        foreach (var method in facadeMethods)
        {
            if (!baselineFacade.Contains(method))
            {
                problems.Add($"门面方法新增：{method}（更新基线并单独提交）");
            }
        }

        var baselineDecode = NormalizeFieldMap(baseline["decodeRequestFields"]);
        var baselineEncode = NormalizeFieldMap(baseline["encodeRequestFields"]);
        foreach (var (name, type) in baselineDecode)
        {
            if (!decodeRequestFields.TryGetValue(name, out var current))
            {
                problems.Add($"DecodeRequest 字段被删除或改名：{name}（字段只增不改）");
            }
            else if (type is not null && current != type)
            {
                problems.Add($"DecodeRequest 字段类型变更：{name}（{type} → {current}）");
            }
        }

        foreach (var (name, type) in baselineEncode)
        {
            if (!encodeRequestFields.TryGetValue(name, out var current))
            {
                problems.Add($"EncodeRequest 字段被删除或改名：{name}（字段只增不改）");
            }
            else if (type is not null && current != type)
            {
                problems.Add($"EncodeRequest 字段类型变更：{name}（{type} → {current}）");
            }
        }

        var addedDecode = decodeRequestFields.Keys.Where(name => !baselineDecode.ContainsKey(name)).ToList();
        var addedEncode = encodeRequestFields.Keys.Where(name => !baselineEncode.ContainsKey(name)).ToList();

        if (!checkOnly)
        {
            Console.WriteLine("架构不变量报告");
            Console.WriteLine($"  codec 入口签名：{entries.Canonical ?? "不一致"}（{entries.Signatures.Count} 种）");
            Console.WriteLine($"  DecodeRequest 字段：{decodeRequestFields.Count} 个（新增 {addedDecode.Count}：{(addedDecode.Count > 0 ? string.Join(", ", addedDecode) : "无")}）");
            Console.WriteLine($"  EncodeRequest 字段：{encodeRequestFields.Count} 个（新增 {addedEncode.Count}：{(addedEncode.Count > 0 ? string.Join(", ", addedEncode) : "无")}）");
            Console.WriteLine($"  能力表覆盖：{capability.TableFormats.Count} / {capability.EnumFormats.Count} 格式");
            Console.WriteLine($"  编码入口成对：{encodePairs.ByteEncoders.Count} 字节 + {encodePairs.FloatEncoders.Count} 浮点");
            Console.WriteLine($"  门面方法集合：{facadeMethods.Count} 个");
            Console.WriteLine($"  AOT 探针覆盖：{aot.Methods.Count - aot.Missing.Count} / {aot.Methods.Count} 门面方法");
            Console.WriteLine($"  违规：{problems.Count}");
        }

        if (checkOnly && problems.Count > 0)
        {
            foreach (var problem in problems)
            {
                Console.Error.WriteLine($"架构不变量违规：{problem}");
            }

            return Tool.Fail;
        }

        if (checkOnly)
        {
            Console.WriteLine($"架构不变量通过（入口签名 1 种、门面参数上限 9、依赖方向与入口成对、门面方法 {facadeMethods.Count} 个、DecodeRequest 字段 {decodeRequestFields.Count} 个、EncodeRequest 字段 {encodeRequestFields.Count} 个、AOT 覆盖 {aot.Methods.Count}/{aot.Methods.Count}、能力表 {capability.TableFormats.Count} 格式）");
        }

        return Tool.Ok;
    }

    private static JsonObject ToJsonObject(Dictionary<string, string> fields)
    {
        var node = new JsonObject();
        foreach (var (name, type) in fields)
        {
            node[name] = type;
        }

        return node;
    }

    private static JsonArray ToJsonArray(IEnumerable<string> values)
    {
        var array = new JsonArray();
        foreach (var value in values)
        {
            array.Add(value);
        }

        return array;
    }

    private static List<string> CodecProjects() =>
        Directory.EnumerateDirectories(SrcRoot)
            .Select(dir => Path.GetFileName(dir))
            .Where(name => name.StartsWith("ImgCs.Codecs.", StringComparison.Ordinal))
            .ToList();

    /** 按顶层逗号切分参数串，跳过泛型尖括号与嵌套括号内部。 */
    private static List<string> SplitParams(string text)
    {
        var parts = new List<string>();
        var depth = 0;
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch is '<' or '(' or '[')
            {
                depth++;
            }
            else if (ch is '>' or ')' or ']')
            {
                depth--;
            }
            else if (ch == ',' && depth == 0)
            {
                parts.Add(text[start..i].Trim());
                start = i + 1;
            }
        }

        var tail = text[start..].Trim();
        if (tail.Length > 0)
        {
            parts.Add(tail);
        }

        return parts.Where(part => part.Length > 0).ToList();
    }

    /**
     * 从方法名后的 '(' 起做括号配对，返回参数串（G-2）。
     * 原实现用 [^)]* 会在 default(DecodeOptions) 的 ')' 处截断：参数列表被误判为更短，
     * 多参数方法因此漏过上限检查。这里按嵌套深度扫描并跳过字符串字面量。
     */
    private static string? ExtractArguments(string text, int openIndex)
    {
        var depth = 0;
        char? quote = null;
        for (var i = openIndex; i < text.Length; i++)
        {
            var ch = text[i];
            if (quote is not null)
            {
                if (ch == '\\')
                {
                    i++;
                    continue;
                }

                if (ch == quote)
                {
                    quote = null;
                }

                continue;
            }

            if (ch is '"' or '\'')
            {
                quote = ch;
                continue;
            }

            if (ch == '(')
            {
                depth++;
            }
            else if (ch == ')')
            {
                depth--;
                if (depth == 0)
                {
                    return text[(openIndex + 1)..i];
                }
            }
        }

        return null;
    }

    private static string NormalizeSignature(List<string> parameters) =>
        string.Join(", ", parameters.Select(parameter => Regex.Replace(parameter, @"\s+", " ").Trim()));

    // 检查 1：codec 解码入口签名一致（只认 in DecodeRequest 的入口，内部解码器方法不参与）
    private static (List<string> Problems, string? Canonical, Dictionary<string, List<string>> Signatures) CheckCodecEntries()
    {
        var problems = new List<string>();
        var signatures = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var project in CodecProjects())
        {
            var found = 0;
            foreach (var path in Tool.WalkCs(Path.Combine(SrcRoot, project)))
            {
                var text = Tool.ReadText(path);
                foreach (Match match in Regex.Matches(text, @"static\s+bool\s+TryDecode\s*\(\s*(in\s+DecodeRequest[^)]*)\)"))
                {
                    var signature = NormalizeSignature(SplitParams(match.Groups[1].Value));
                    found++;
                    if (!signatures.TryGetValue(signature, out var files))
                    {
                        signatures[signature] = files = new List<string>();
                    }

                    files.Add(path.Replace('\\', '/'));
                }
            }

            if (found == 0 && !CodecEntryExempt.ContainsKey(project))
            {
                problems.Add($"{project}：未找到 TryDecode(in DecodeRequest, out DecodeResult) 入口");
            }
        }

        if (signatures.Count > 1)
        {
            foreach (var (signature, files) in signatures)
            {
                problems.Add($"入口签名不一致：({signature}) 出现于 {string.Join(", ", files)}");
            }
        }

        var canonical = signatures.Count == 1 ? signatures.Keys.First() : null;
        return (problems, canonical, signatures);
    }

    // 检查 2：门面公开方法参数上限（G-2：括号配对扫描，不被 default(...) 截断）
    // 上限 9：编码入口的既定形态是 rgba/width/height/stride/options/destination/
    // bytesWritten/error/sourceFormat 九项（S-1 的源布局参数不放选项里，见 ADR-027）。
    private static List<string> CheckFacadeParams(int limit = 9)
    {
        var problems = new List<string>();
        foreach (var path in Tool.WalkCs(Path.Combine(SrcRoot, "ImgCs")))
        {
            var text = Tool.ReadText(path);
            foreach (Match match in Regex.Matches(text, @"public\s+static\s+[A-Za-z0-9_<>\[\], .?]+\s+([A-Za-z_][A-Za-z0-9_]*)\s*\("))
            {
                var openIndex = match.Index + match.Length - 1;
                var args = ExtractArguments(text, openIndex);
                if (args is null)
                {
                    continue;
                }

                var count = SplitParams(args).Count;
                if (count > limit)
                {
                    var line = text[..match.Index].Replace("\r\n", "\n").Split('\n').Length;
                    problems.Add($"{path.Replace('\\', '/')}:{line}：{match.Groups[1].Value} 有 {count} 个参数（上限 {limit}）");
                }
            }
        }

        return problems;
    }

    /** 读取请求结构的字段名 → 声明类型（G-8）。只取指定 struct 到下一个 struct 之间的块。 */
    private static Dictionary<string, string> ReadRequestFields(string path, string structName, string nextStructName)
    {
        var text = Tool.ReadText(path);
        var start = text.IndexOf($"struct {structName}", StringComparison.Ordinal);
        var end = text.IndexOf($"struct {nextStructName}", StringComparison.Ordinal);
        var block = start >= 0 && end > start ? text[start..end] : text;
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match match in Regex.Matches(block, @"public\s+readonly\s+([A-Za-z0-9_<>\[\], .?]+?)\s+([A-Za-z_][A-Za-z0-9_]*)\s*;"))
        {
            fields[match.Groups[2].Value] = Regex.Replace(match.Groups[1].Value, @"\s+", " ").Trim();
        }

        return fields;
    }

    // 检查 4：能力表条目数与格式数
    private static (List<string> Problems, List<string> TableFormats, List<string> EnumFormats) CheckCapabilityCoverage()
    {
        var tableText = Tool.ReadText("src/ImgCs.Core/Capabilities/CodecCapabilityTable.cs");
        var tableFormats = Regex.Matches(tableText, @"new\(ImageFormat\.(\w+)")
            .Select(match => match.Groups[1].Value)
            .Where(name => name != "Unknown")
            .ToList();
        var enumText = Tool.ReadText("src/ImgCs.Abstractions/ImageFormat.cs");
        var enumFormats = Regex.Matches(enumText, @"^\s*([A-Za-z_][A-Za-z0-9_]*)\s*=\s*[0-9]+", RegexOptions.Multiline)
            .Select(match => match.Groups[1].Value)
            .Where(name => name != "Unknown")
            .ToList();
        var problems = new List<string>();
        var missing = enumFormats.Where(name => !tableFormats.Contains(name)).ToList();
        var extra = tableFormats.Where(name => !enumFormats.Contains(name)).ToList();
        if (missing.Count > 0)
        {
            problems.Add($"能力表缺少格式：{string.Join(", ", missing)}");
        }

        if (extra.Count > 0)
        {
            problems.Add($"能力表含未定义格式：{string.Join(", ", extra)}");
        }

        return (problems, tableFormats, enumFormats);
    }

    // 检查 5：依赖方向（ADR-027 不变量 1）。按 csproj 的 ProjectReference 判定。
    private static List<string> CheckDependencyDirections()
    {
        var problems = new List<string>();
        List<string> ReadRefs(string path) =>
            Regex.Matches(Tool.ReadText(path), @"ProjectReference\s+Include=""[^""]*?([A-Za-z0-9_.]+)\.csproj""")
                .Select(match => match.Groups[1].Value)
                .ToList();
        void Allow(string path, List<string> allowed, string label)
        {
            foreach (var reference in ReadRefs(path))
            {
                if (!allowed.Contains(reference, StringComparer.Ordinal))
                {
                    problems.Add($"{label} 非法引用：{reference}");
                }
            }
        }

        Allow("src/ImgCs.Abstractions/ImgCs.Abstractions.csproj", [], "Abstractions");
        Allow("src/ImgCs.Core/ImgCs.Core.csproj", ["ImgCs.Abstractions"], "Core");
        Allow("src/ImgCs.Imaging/ImgCs.Imaging.csproj", ["ImgCs.Abstractions"], "Imaging");
        foreach (var project in CodecProjects())
        {
            Allow($"src/{project}/{project}.csproj", ["ImgCs.Core", "ImgCs.Abstractions"], $"src/{project}/{project}.csproj");
        }

        var facadeAllowed = new List<string> { "ImgCs.Core", "ImgCs.Abstractions" };
        facadeAllowed.AddRange(CodecProjects());
        Allow("src/ImgCs/ImgCs.csproj", facadeAllowed, "门面");
        return problems;
    }

    // 检查 6：编码入口与上界入口成对（ADR-027 不变量 3）。
    private static (List<string> Problems, List<string> ByteEncoders, List<string> FloatEncoders) CheckEncodeBoundPairs()
    {
        var api = string.Join('\n', PublicApiFiles.Where(File.Exists).Select(Tool.ReadText));
        var problems = new List<string>();
        var hasByteBound = api.Contains("static ImgCs.ImageCodec.GetMaxEncodedSize(int width, int height, ImgCs.ImageFormat format) -> int", StringComparison.Ordinal);
        var hasFloatBound = api.Contains("static ImgCs.ImageCodec.GetMaxEncodedSizeFloat(int width, int height, ImgCs.ImageFormat format) -> int", StringComparison.Ordinal);
        var byteEncoders = Regex.Matches(api, @"static ImgCs\.ImageCodec\.(TryEncode\w*)\(System\.ReadOnlySpan<byte>")
            .Select(match => match.Groups[1].Value)
            .ToList();
        var floatEncoders = Regex.Matches(api, @"static ImgCs\.ImageCodec\.(TryEncode\w*)\(System\.ReadOnlySpan<float>")
            .Select(match => match.Groups[1].Value)
            .ToList();
        if (byteEncoders.Count > 0 && !hasByteBound)
        {
            problems.Add("存在字节域编码入口但缺少 GetMaxEncodedSize 上界入口");
        }

        if (floatEncoders.Count > 0 && !hasFloatBound)
        {
            problems.Add("存在浮点编码入口但缺少 GetMaxEncodedSizeFloat 上界入口");
        }

        return (problems, byteEncoders, floatEncoders);
    }

    // 检查 7：门面公开方法集合（ADR-027 不变量 4）。增删方法必须显式更新基线。
    private static List<string> ReadFacadeMethods()
    {
        var api = string.Join('\n', PublicApiFiles.Where(File.Exists).Select(Tool.ReadText));
        return Regex.Matches(api, @"static ImgCs\.ImageCodec\.(\w+)\(")
            .Select(match => match.Groups[1].Value)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();
    }

    /** 从 openIndex 的 '{' 起做括号配对，返回块内文本。 */
    private static string? ExtractBraces(string text, int openIndex)
    {
        var depth = 0;
        for (var i = openIndex; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch == '{')
            {
                depth++;
            }
            else if (ch == '}')
            {
                depth--;
                if (depth == 0)
                {
                    return text[(openIndex + 1)..i];
                }
            }
        }

        return null;
    }

    // 检查 9：选项校验三层（F-4，B-2 逐属性化）
    // 判据：每个含 init 的公开属性，块内必须有校验标记；bool/byte 全值域合法或白名单例外。
    // 文件级检查曾放过 PixelFormat 的缺校验：只要文件里出现过任意一次 throw 就绿（2026-12-06 审计 B-2）。
    private static List<string> CheckOptionGuards()
    {
        string[] markers = ["OptionGuard.", "OptionRange.", "ArgumentOutOfRangeException"];
        var problems = new List<string>();
        foreach (var path in OptionFiles)
        {
            var text = Tool.ReadText(path);
            foreach (Match match in Regex.Matches(text, @"public\s+(?!readonly\b|struct\b|class\b|enum\b|record\b|interface\b|static\b)([A-Za-z0-9_<>\[\], .?]+?)\s+([A-Za-z_][A-Za-z0-9_]*)\s*\{"))
            {
                var type = match.Groups[1].Value.Trim();
                var name = match.Groups[2].Value;
                var body = ExtractBraces(text, match.Index + match.Length - 1);
                if (body is null || !body.Contains("init", StringComparison.Ordinal))
                {
                    continue;
                }

                if (name is "get" or "init")
                {
                    continue;
                }

                if (type is "bool" or "byte")
                {
                    continue;
                }

                if (GuardExemptProperties.ContainsKey(name))
                {
                    continue;
                }

                if (!markers.Any(marker => body.Contains(marker, StringComparison.Ordinal)))
                {
                    problems.Add($"{path}: {name} 的 init 缺少值域校验（ADR-027 三层规则；确需豁免请登记白名单与理由）");
                }
            }
        }

        return problems;
    }

    // 检查 8：AOT 探针覆盖全部门面方法（G-5）。缺任一方法即判红。
    private static (List<string> Methods, List<string> Missing) CheckAotCoverage()
    {
        var api = string.Join('\n', PublicApiFiles.Where(File.Exists).Select(Tool.ReadText));
        var methods = Regex.Matches(api, @"static ImgCs\.ImageCodec\.(\w+)\(")
            .Select(match => match.Groups[1].Value)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();
        var probe = Tool.ReadText("tools/aot-probe/ImgCs.AotProbe/Program.cs");
        var missing = methods.Where(name => !probe.Contains($"ImageCodec.{name}(", StringComparison.Ordinal)).ToList();
        return (methods, missing);
    }

    /** 旧基线的字段表：兼容两种格式（数组 = 无类型旧格式；对象 = name → type）。 */
    private static Dictionary<string, string?> NormalizeFieldMap(JsonNode? value)
    {
        if (value is JsonArray array)
        {
            return array
                .Select(node => node?.GetValue<string>() ?? "")
                .Where(name => name.Length > 0)
                .ToDictionary(name => name, _ => (string?)null, StringComparer.Ordinal);
        }

        var map = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (value is JsonObject obj)
        {
            foreach (var (name, node) in obj)
            {
                map[name] = node?.GetValue<string>();
            }
        }

        return map;
    }

    /** G-6：写基线前拒绝放宽。返回违规列表（非空即不写）。 */
    private static List<string> BaselineRelaxations(JsonNode? previous, JsonObject next)
    {
        var problems = new List<string>();
        if (previous is null)
        {
            return problems;
        }

        var previousSignature = previous["codecEntrySignature"]?.GetValue<string>();
        var nextSignature = next["codecEntrySignature"]?.GetValue<string>();
        if (previousSignature is not null && previousSignature != nextSignature)
        {
            problems.Add($"入口签名变更：旧 ({previousSignature}) → 新 ({nextSignature})");
        }

        foreach (var key in new[] { "decodeRequestFields", "encodeRequestFields" })
        {
            var oldFields = NormalizeFieldMap(previous[key]);
            var newFields = NormalizeFieldMap(next[key]);
            foreach (var (name, type) in oldFields)
            {
                if (!newFields.TryGetValue(name, out var current))
                {
                    problems.Add($"{key} 字段被删除或改名：{name}");
                }
                else if (type is not null && current != type)
                {
                    problems.Add($"{key} 字段类型变更：{name}（{type} → {current}）");
                }
            }
        }

        return problems;
    }
}
