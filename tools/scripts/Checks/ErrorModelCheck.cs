// 错误模型一致性门禁（ADR-024）。三套错误枚举共用一批通用概念，数值必须一致；
// 同一枚举内数值不得重复；旧名 BufferTooSmall 不得复活。
// 用法：dotnet tools/scripts/error-model-check.cs [--check]   未命中即 exit 1（仅 --check）
using System.Globalization;
using System.Text.RegularExpressions;

internal static class ErrorModelCheck
{
    // 通用概念 → 约定数值。三套枚举出现这些名称时必须取同一值。
    private static readonly Dictionary<string, int> Common = new(StringComparer.Ordinal)
    {
        ["None"] = 0,
        ["UnsupportedFeature"] = 4,
        ["DimensionTooLarge"] = 5,
        ["DestinationTooSmall"] = 6,
        ["InvalidArgument"] = 8,
    };

    private static readonly (string File, string Type)[] Sources =
    [
        ("src/ImgCs.Abstractions/DecodeError.cs", "DecodeError"),
        ("src/ImgCs.Abstractions/EncodeError.cs", "EncodeError"),
        ("src/ImgCs.Imaging/ImagingTypes.cs", "ProcessingError"),
    ];

    public static int Run(string[] args)
    {
        var problems = new List<string>();
        var seen = new List<string>();

        foreach (var (file, type) in Sources)
        {
            var text = Tool.ReadText(file);
            var members = EnumMembers(text, type);
            if (members is null)
            {
                problems.Add($"{file}: 未找到 enum {type}");
                continue;
            }

            seen.Add($"{type}: {string.Join(", ", members.Select(x => $"{x.Name}={x.Value}"))}");

            var byValue = new Dictionary<int, string>();
            foreach (var (name, value) in members)
            {
                if (Common.TryGetValue(name, out var expected) && expected != value)
                {
                    problems.Add($"{type}.{name} = {value}，约定值 {expected}（ADR-024）");
                }

                if (name == "BufferTooSmall")
                {
                    problems.Add($"{type}.BufferTooSmall 已并入 DestinationTooSmall，不得复活");
                }

                if (byValue.TryGetValue(value, out var existing))
                {
                    problems.Add($"{type} 数值重复：{existing} 与 {name} 都是 {value}");
                }

                byValue[value] = name;
            }
        }

        if (problems.Count == 0)
        {
            foreach (var line in seen)
            {
                Console.WriteLine(line);
            }

            Console.WriteLine("错误模型门禁通过：三套枚举通用概念数值一致");
            return Tool.Ok;
        }

        foreach (var problem in problems)
        {
            Console.Error.WriteLine($"  {problem}");
        }

        Console.Error.WriteLine($"错误模型门禁失败：{problems.Count} 项");
        return Tool.Fail;
    }

    private static List<(string Name, int Value)>? EnumMembers(string text, string typeName)
    {
        var head = Regex.Match(text, $@"\benum\s+{typeName}\b[^{{]*\{{");
        if (!head.Success)
        {
            return null;
        }

        var depth = 0;
        var start = head.Index + head.Length;
        var end = start;
        for (var i = start - 1; i < text.Length; i++)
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
                    end = i;
                    break;
                }
            }
        }

        var body = text[start..end];
        var members = new List<(string Name, int Value)>();
        foreach (Match match in Regex.Matches(body, @"^\s*([A-Za-z_][A-Za-z0-9_]*)\s*=\s*([0-9]+)", RegexOptions.Multiline))
        {
            members.Add((match.Groups[1].Value, int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture)));
        }

        return members;
    }
}
