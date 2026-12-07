// 文档符号存在性门禁（任务 O-11）：文档里用反引号写出的本库类型与成员名，必须在源码中有定义。
// 拦的是「文档声称存在、代码里没有」这类漂移（先例：PooledBuffer、ImageLimits 曾在文档里有、代码里无）。
// 用法：
//   dotnet tools/scripts/doc-symbol-check.cs            打印所有未命中的标识符（按文件分组），exit 0
//   dotnet tools/scripts/doc-symbol-check.cs --check    有未命中即 exit 1
// 判据：
//   · 扫描范围见 SCANNED_DOCS。ADR 与 docs/design/ 记录的是历史决策与草案，名称可以已被删除，不纳入。
//   · 标识符形态：反引号包裹、PascalCase、长度 > 4。全小写路径、短名称不扫。
//   · 「已定义」= src/、tests/ 或 bench/ 任一 .cs 中出现以下任一形态：
//       类型声明（class/struct/enum/interface/record/delegate Name）
//       枚举成员或常量（Name = 数字 / Name, 且位于类型体内）
//       任意成员声明（修饰符 ... Name 后跟 ( { ; => =）
//     用 tests/ 与 bench/ 也算，是因为架构文档会引用测试类名与探针名作为门禁或测量载体。
//   · 以 Xxx 开头的名称是文档占位符，跳过。
//   · 「删除 X」「移除 X」里的 X 是历史陈述（名称本就不该存在），跳过。只豁免紧邻的那一个名称。
//   · ALLOWED 是确定属于外部的类型与术语。新增命中先判断是否脚本的识别缺陷，再考虑进清单。
using System.Text.RegularExpressions;

internal static class DocSymbolCheck
{
    private static readonly string[] ScannedDocs =
    [
        "docs/architecture.md",
        "docs/requirements.md",
        "docs/format-scope.md",
        "docs/performance-plan.md",
        "docs/usage.md",
        "README.md",
        ".ai/state.md",
    ];

    // 文档会引用但不是本库定义的类型与名称。
    private static readonly HashSet<string> Allowed = new(StringComparer.Ordinal)
    {
        // BCL / 框架
        "Span", "ReadOnlySpan", "Memory", "ReadOnlyMemory", "Array", "String", "Stream", "MemoryStream",
        "Vector64", "Vector128", "Vector256", "Vector512", "Vector", "Int32", "Int64", "Byte", "Boolean", "Single", "Double",
        "Task", "ValueTask", "Thread", "Interlocked", "HashCode", "BitConverter", "Stopwatch", "Dictionary",
        "ArrayPool", "ConditionalWeakTable", "ConcurrentBag", "ICollection", "IEnumerable", "IReadOnlyList",
        "IOException", "NotSupportedException", "ArgumentOutOfRangeException", "ArgumentNullException", "InvalidOperationException",
        "OverflowException", "FormatException", "ObjectDisposedException", "Activator",
        // MSBuild / 发布属性（不是 C# 符号）
        "IsAotCompatible",
        // 语言、编译器与特性
        "InternalsVisibleTo", "AggressiveInlining", "AggressiveOptimization", "MethodImpl", "MethodImplOptions",
        "Nullable", "RuntimeHelpers", "GetTimestamp", "NativeAOT", "DOTNET_TieredPGO", "DOTNET_TieredCompilation",
        // 外部工具与包
        "BenchmarkDotNet", "Stryker", "Coverlet", "ReportGenerator", "Roslyn", "JitDisasm", "Crc32",
        // 格式与规范术语
        "EXIF", "JPEG", "PNG", "GIF", "BMP", "TIFF", "WebP", "QOI", "TGA", "PBM", "ICO", "CUR", "ANI", "EXR",
        "Deflate", "Inflate", "LZW", "RLE", "Huffman", "ICC", "JFIF", "Exif", "XMP", "IPTC",
        // 项目文件与流程名
        "README", "CHANGELOG", "LICENSE",
    };

    // 文件扩展名：反引号里的 `Type.cs`、`PublicAPI.Unshipped.txt` 形态是文件名，不是成员引用。
    private static readonly HashSet<string> FileExtensions = new(StringComparer.Ordinal)
    {
        "txt", "cs", "md", "json", "mjs", "js", "sh", "ps1", "yaml", "yml", "xml", "props", "targets",
        "csproj", "slnx", "sln", "config", "csv", "html", "svg", "png", "log",
    };

    private static readonly Regex TypePattern = new(@"\b(?:class|struct|enum|interface|record|delegate)\s+([A-Z][A-Za-z0-9_]*)");
    private static readonly Regex MemberPattern = new(@"\b([A-Z][A-Za-z0-9_]{4,})\s*(?:\(|=>|\{|;)");
    private static readonly Regex EnumMemberPattern = new(@"^\s*([A-Z][A-Za-z0-9_]{4,})\s*,\s*$", RegexOptions.Multiline);
    private static readonly Regex EnumOrConstPattern = new(@"\b([A-Z][A-Za-z0-9_]{4,})\s*=\s*(?:0x|-?[0-9]|true|false|"")");
    private static readonly Regex DocPattern = new(@"`([A-Z][A-Za-z0-9_.]{4,})`");
    private static readonly Regex CallPattern = new(@"\b([A-Z][A-Za-z0-9_]*)\.([A-Z][A-Za-z0-9_]*)\s*\(");
    private static readonly Regex RemovalPrefix = new(@"(?:已删除|删除|移除)\s*$");

    public static int Run(string[] args)
    {
        var checkOnly = args.Contains("--check");
        var files = ListSourceFiles("src")
            .Concat(ListSourceFiles("tests"))
            .Concat(ListSourceFiles("bench"))
            .ToList();
        var (defined, typeNames) = CollectDefinedNames(files);

        // 第一遍：收集文档里出现的「类型.成员」对，只保留左侧是本库类型的。
        var pairs = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var docTexts = new List<(string Doc, string Text)>();
        foreach (var doc in ScannedDocs)
        {
            if (!File.Exists(doc))
            {
                continue;
            }

            var text = Tool.ReadText(doc);
            docTexts.Add((doc, text));
            foreach (Match match in DocPattern.Matches(text))
            {
                var split = SplitQualified(match.Groups[1].Value);
                if (split is null || !typeNames.Contains(split.Value.TypeName))
                {
                    continue;
                }

                if (!pairs.TryGetValue(split.Value.TypeName, out var members))
                {
                    pairs[split.Value.TypeName] = members = new HashSet<string>(StringComparer.Ordinal);
                }

                members.Add(split.Value.Member);
            }

            // 代码块里的静态调用形态（Type.Member(）同样纳入校验：反引号只覆盖正文提及，
            // 示例代码里的入口名此前无人检查（2026-12-05：README 的 TryEncodeFloat 长期指向不存在的门面方法）。
            foreach (Match match in CallPattern.Matches(text))
            {
                var typeName = match.Groups[1].Value;
                if (!typeNames.Contains(typeName))
                {
                    continue;
                }

                if (!pairs.TryGetValue(typeName, out var members))
                {
                    pairs[typeName] = members = new HashSet<string>(StringComparer.Ordinal);
                }

                members.Add(match.Groups[2].Value);
            }
        }

        // 第二遍：按类型体校验限定名。
        var qualified = CollectQualifiedMembers(files, pairs);
        var missing = new List<(string Doc, List<string> Names)>();

        foreach (var (doc, text) in docTexts)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var names = new List<string>();

            void AddMissing(string name)
            {
                if (seen.Add(name))
                {
                    names.Add(name);
                }
            }

            foreach (Match match in DocPattern.Matches(text))
            {
                var name = match.Groups[1].Value;
                if (seen.Contains(name))
                {
                    continue;
                }

                // 文档占位符：任一段以 Xxx 开头（如 ImgCs.Codecs.Xxx）。
                if (name.Split('.').Any(part => part.StartsWith("Xxx", StringComparison.Ordinal)))
                {
                    continue;
                }

                var split = SplitQualified(name);
                if (split is not null && typeNames.Contains(split.Value.TypeName))
                {
                    var key = $"{split.Value.TypeName}.{split.Value.Member}";
                    if (qualified.Contains(key) || IsRemovalMention(text, match.Index))
                    {
                        continue;
                    }

                    AddMissing(key);
                    continue;
                }

                // 含点但左侧不是本库类型：命名空间、外部类型，或文件名（最后一段小写开头）。
                // 文件名形态：扩展名白名单直接放行，其余退回第一段做裸名检查（如 Quantizer.cs）。
                if (name.Contains('.', StringComparison.Ordinal))
                {
                    var parts = name.Split('.');
                    var last = parts[^1];
                    if (!Regex.IsMatch(last, "^[A-Z]"))
                    {
                        if (FileExtensions.Contains(last.ToLowerInvariant()))
                        {
                            continue;
                        }

                        var head = parts[0];
                        if (!defined.Contains(head) && !Allowed.Contains(head))
                        {
                            AddMissing(name);
                        }
                    }

                    continue;
                }

                if (defined.Contains(name) || Allowed.Contains(name))
                {
                    continue;
                }

                // 「删除 X」「移除 X」是历史陈述：名称本就不该存在。只豁免紧邻的这一个名称，不豁免整行。
                if (IsRemovalMention(text, match.Index))
                {
                    continue;
                }

                AddMissing(name);
            }

            // 代码块静态调用：Type.Member( 必须能在该类型体中找到成员。
            foreach (Match match in CallPattern.Matches(text))
            {
                var typeName = match.Groups[1].Value;
                if (!typeNames.Contains(typeName))
                {
                    continue;
                }

                var key = $"{typeName}.{match.Groups[2].Value}";
                if (seen.Contains(key) || qualified.Contains(key))
                {
                    continue;
                }

                AddMissing(key);
            }

            if (names.Count > 0)
            {
                missing.Add((doc, names));
            }
        }

        if (missing.Count == 0)
        {
            Console.WriteLine("文档符号门禁通过（扫描 " + ScannedDocs.Length + " 份文档）");
            return Tool.Ok;
        }

        var total = 0;
        foreach (var (doc, names) in missing)
        {
            total += names.Count;
            Console.Error.WriteLine($"{doc}：{names.Count} 个标识符在源码中无定义");
            foreach (var name in names)
            {
                Console.Error.WriteLine($"  {name}");
            }
        }

        Console.Error.WriteLine($"共 {total} 处未命中。");
        return checkOnly ? Tool.Fail : Tool.Ok;
    }

    private static List<string> ListSourceFiles(string root)
    {
        // 用 git 枚举：不依赖 ls，且天然排除 bin/obj（已被 .gitignore 忽略）。
        var (code, output, _) = Tool.Run("git", ["ls-files", root]);
        if (code != 0)
        {
            return [];
        }

        return output
            .Split('\n')
            .Select(line => line.TrimEnd('\r'))
            .Where(line => line.EndsWith(".cs", StringComparison.Ordinal))
            .ToList();
    }

    // 把 src/、tests/、bench/ 的所有 .cs 拼成一份大文本，再用几个宽松形态找「名字是否出现过」。
    // 不做完整语法解析：目的是发现「文档写了、代码完全没有」的名字，宁可多收录也不误报。
    private static (HashSet<string> Defined, HashSet<string> TypeNames) CollectDefinedNames(List<string> files)
    {
        var defined = new HashSet<string>(StringComparer.Ordinal);
        var typeNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            var text = Tool.ReadText(file);
            foreach (Match match in TypePattern.Matches(text))
            {
                defined.Add(match.Groups[1].Value);
                typeNames.Add(match.Groups[1].Value);
            }

            foreach (Match match in MemberPattern.Matches(text))
            {
                defined.Add(match.Groups[1].Value);
            }

            foreach (Match match in EnumMemberPattern.Matches(text))
            {
                defined.Add(match.Groups[1].Value);
            }

            foreach (Match match in EnumOrConstPattern.Matches(text))
            {
                defined.Add(match.Groups[1].Value);
            }
        }

        return (defined, typeNames);
    }

    // 「类型 → 成员名集合」。只解析文档里实际出现的限定名，避免全库语法分析。
    // 覆盖 partial 类型（同一类型名在多个文件各有一段体）与嵌套类型（成员含在体文本内）。
    // 判据宽松：成员名出现在类型体文本中即视为已定义；注释与字符串也会命中，与既有宽松判据一致。
    private static HashSet<string> CollectQualifiedMembers(List<string> files, Dictionary<string, HashSet<string>> pairs)
    {
        var bodies = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            var text = Tool.ReadText(file);
            foreach (var typeName in pairs.Keys)
            {
                var regex = new Regex($@"\b(?:class|struct|enum|interface|record)\s+{Regex.Escape(typeName)}\b");
                foreach (Match match in regex.Matches(text))
                {
                    var braceStart = text.IndexOf('{', match.Index);
                    if (braceStart < 0)
                    {
                        continue;
                    }

                    var depth = 0;
                    var i = braceStart;
                    for (; i < text.Length; i++)
                    {
                        if (text[i] == '{')
                        {
                            depth++;
                        }
                        else if (text[i] == '}')
                        {
                            depth--;
                            if (depth == 0)
                            {
                                i++;
                                break;
                            }
                        }
                    }

                    var body = text[braceStart..i];
                    if (!bodies.TryGetValue(typeName, out var list))
                    {
                        bodies[typeName] = list = new List<string>();
                    }

                    list.Add(body);
                }
            }
        }

        var qualified = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (typeName, members) in pairs)
        {
            var text = string.Join("\n", bodies.TryGetValue(typeName, out var list) ? list : []);
            foreach (var member in members)
            {
                if (Regex.IsMatch(text, $@"\b{Regex.Escape(member)}\b"))
                {
                    qualified.Add($"{typeName}.{member}");
                }
            }
        }

        return qualified;
    }

    // 反引号里的名称可能是限定形态（Type.Member、Ns.Type.Member）。取最后两段作为
    // 「类型 + 成员」，左侧类型名在源码有定义时按类型体严格校验；不是本库类型则视为外部名称放行。
    private static (string TypeName, string Member)? SplitQualified(string name)
    {
        var parts = name.Split('.');
        if (parts.Length < 2)
        {
            return null;
        }

        var typeName = parts[^2];
        var member = parts[^1];
        if (!Regex.IsMatch(typeName, "^[A-Z]") || !Regex.IsMatch(member, "^[A-Z]"))
        {
            return null;
        }

        return (typeName, member);
    }

    // 反引号名称之前紧邻「删除/移除/已删除」且中间最多隔一个空格，视为历史陈述。
    // 只看名称前面 12 个字符，避免「删除 A、新增 B」把 B 也放行。
    private static bool IsRemovalMention(string text, int nameIndex)
    {
        var prefix = text[Math.Max(0, nameIndex - 12)..nameIndex];
        return RemovalPrefix.IsMatch(prefix);
    }
}
