// 公开 struct 的布局基线（ADR-027 §3）：字段增删/改名/改类型必须显式更新基线并升主版本。
// 基线更新：设置环境变量 IMGCS_STRUCT_BASELINE_WRITE=1 跑一次本测试，然后把
// tools/public-struct-baseline.json 的变更单独提交（提交信息带 api-baseline: 前缀）。
// 测试内不提供 --write-baseline 开关，避免随手放宽门禁。
using System.Reflection;
using System.Text.Json;
using ImgCs;
using ImgCs.Imaging;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Api")]
public class PublicStructLayoutTests
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    [Fact]
    public void PublicStructLayouts_MatchBaseline()
    {
        var actual = CollectLayouts();
        var path = Path.Combine(RepoRoot, "tools", "public-struct-baseline.json");

        if (Environment.GetEnvironmentVariable("IMGCS_STRUCT_BASELINE_WRITE") == "1")
        {
            File.WriteAllText(path, JsonSerializer.Serialize(actual, JsonOptions));
            return;
        }

        Assert.True(File.Exists(path), $"缺少 {path}；设置 IMGCS_STRUCT_BASELINE_WRITE=1 生成");
        var expected = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(
            File.ReadAllText(path), JsonOptions);

        Assert.NotNull(expected);
        foreach (var (typeName, fields) in expected)
        {
            Assert.True(actual.ContainsKey(typeName), $"公开 struct 被删除或改名：{typeName}");
            var actualFields = actual[typeName];
            Assert.Equal(fields.Count, actualFields.Count);
            foreach (var (fieldName, fieldType) in fields)
            {
                Assert.True(actualFields.ContainsKey(fieldName), $"{typeName} 字段被删除或改名：{fieldName}");
                Assert.Equal(fieldType, actualFields[fieldName]);
            }
        }

        foreach (var typeName in actual.Keys)
        {
            Assert.True(expected.ContainsKey(typeName), $"新增公开 struct：{typeName}（更新基线并升版本）");
        }
    }

    /// <summary>三个公开程序集里所有 public struct 的实例字段（含私有 backing field）与类型。</summary>
    private static Dictionary<string, Dictionary<string, string>> CollectLayouts()
    {
        Assembly[] assemblies = [typeof(ImageCodec).Assembly, typeof(PixelFormat).Assembly, typeof(ImageOps).Assembly];
        var result = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var assembly in assemblies)
        {
            foreach (var type in assembly.GetTypes())
            {
                if (!type.IsPublic || !type.IsValueType || type.IsEnum || type.IsPrimitive) continue;
                if (type.IsGenericTypeDefinition) continue;

                var fields = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                {
                    fields[field.Name] = TypeName(field.FieldType);
                }

                result[type.FullName ?? type.Name] = fields;
            }
        }

        return new Dictionary<string, Dictionary<string, string>>(
            result.OrderBy(pair => pair.Key, StringComparer.Ordinal),
            StringComparer.Ordinal);
    }

    /// <summary>稳定类型名（简单名 + 泛型参数），不含程序集版本，跨运行时可比。</summary>
    private static string TypeName(Type type)
    {
        if (!type.IsGenericType) return type.Name;
        var name = type.Name.Split('`')[0];
        var args = string.Join(",", type.GetGenericArguments().Select(TypeName));
        return $"{name}<${args}>";
    }

    private static string RepoRoot
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ImgCs.slnx")))
            {
                dir = dir.Parent;
            }

            Assert.NotNull(dir);
            return dir.FullName;
        }
    }
}
