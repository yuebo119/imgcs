using System.Text.RegularExpressions;
using Xunit;

namespace ImgCs.ArchitectureTests;

/// <summary>
/// 依赖方向断言（ADR-001）：Codecs 互不引用、Core 只引用 Abstractions、门面只向下引用。
/// 判据取自各工程声明的 ProjectReference 图，与工程文件单一事实源一致；
/// 运行时程序集引用在空项目上会被编译器丢弃，不能作为边界判据。
/// </summary>
public class DependencyDirectionTests
{
    private static readonly string[] CodecAssemblies =
    [
        "ImgCs.Codecs.Jpeg",
        "ImgCs.Codecs.Png",
        "ImgCs.Codecs.Gif",
        "ImgCs.Codecs.Bmp",
        "ImgCs.Codecs.Tiff",
        "ImgCs.Codecs.Webp",
        "ImgCs.Codecs.Qoi",
        "ImgCs.Codecs.Tga",
        "ImgCs.Codecs.Pbm",
        "ImgCs.Codecs.Icon",
        "ImgCs.Codecs.Exr",
    ];

    [Fact]
    public void Core_ReferencesOnlyAbstractionsAndPrimitives()
    {
        var refs = ProjectReferences("src/ImgCs.Core/ImgCs.Core.csproj");
        Assert.Equal(["ImgCs.Abstractions", "ImgCs.Primitives"], refs);
    }

    [Fact]
    public void Primitives_ReferencesOnlyAbstractions()
    {
        var refs = ProjectReferences("src/ImgCs.Primitives/ImgCs.Primitives.csproj");
        Assert.Equal("ImgCs.Abstractions", refs.Single());
    }

    [Fact]
    public void Primitives_IsInternalOnly()
    {
        var dir = Path.Combine(RepoRoot, "src", "ImgCs.Primitives");
        var offenders = Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                        && !f.EndsWith("AssemblyInfo.cs", StringComparison.Ordinal))
            .Where(f => Regex.IsMatch(
                File.ReadAllText(f),
                @"\bpublic\s+(?:(?:static|sealed|abstract|partial|readonly|ref|unsafe)\s+)*(?:class|struct|record|enum|interface|delegate)\b"))
            .Select(Path.GetFileName)
            .ToArray();
        Assert.True(offenders.Length == 0, $"ImgCs.Primitives 应为 internal-only（对外仅经 InternalsVisibleTo），发现 public 类型：{string.Join(", ", offenders)}");
    }

    [Fact]
    public void Core_ReferencesNoCodecs()
    {
        var refs = ProjectReferences("src/ImgCs.Core/ImgCs.Core.csproj");
        AssertNoForbiddenRefs(refs, CodecAssemblies);
    }

    [Fact]
    public void EachCodec_ReferencesCoreAndAbstractionsOnly()
    {
        foreach (var codec in CodecAssemblies)
        {
            var refs = ProjectReferences($"src/{codec}/{codec}.csproj");
            Assert.Contains("ImgCs.Core", refs);
            Assert.Contains("ImgCs.Abstractions", refs);
            AssertNoForbiddenRefs(refs, CodecAssemblies.Where(other => other != codec));
        }
    }

    [Fact]
    public void Facade_ReferencesCodecsAndCoreOnly()
    {
        var refs = ProjectReferences("src/ImgCs/ImgCs.csproj");
        Assert.Contains("ImgCs.Core", refs);
        Assert.Contains("ImgCs.Abstractions", refs);
        foreach (var codec in CodecAssemblies)
        {
            Assert.Contains(codec, refs);
        }

        AssertNoForbiddenRefs(refs, ["ImgCs.TestKit", "ImgCs.Tests", "ImgCs.ArchitectureTests"]);
    }

    [Fact]
    public void Abstractions_HasNoProjectReferences()
    {
        var refs = ProjectReferences("src/ImgCs.Abstractions/ImgCs.Abstractions.csproj");
        Assert.Empty(refs);
    }

    [Fact]
    public void Core_IsInternalOnly()
    {
        var dir = Path.Combine(RepoRoot, "src", "ImgCs.Core");
        var offenders = Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                        && !f.EndsWith("AssemblyInfo.cs", StringComparison.Ordinal))
            .Where(f => Regex.IsMatch(
                File.ReadAllText(f),
                @"\bpublic\s+(?:(?:static|sealed|abstract|partial|readonly|ref|unsafe)\s+)*(?:class|struct|record|enum|interface|delegate)\b"))
            .Select(Path.GetFileName)
            .ToArray();
        Assert.True(offenders.Length == 0, $"ImgCs.Core 应为 internal-only（对外仅经 InternalsVisibleTo），发现 public 类型：{string.Join(", ", offenders)}");
    }

    [Fact]
    public void Imaging_ReferencesPrimitivesAndAbstractionsOnly()
    {
        var refs = ProjectReferences("src/ImgCs.Imaging/ImgCs.Imaging.csproj");
        // ADR-017：Imaging 不再引用 Core，消费者不会连带引入编解码代码。
        Assert.Contains("ImgCs.Primitives", refs);
        Assert.Contains("ImgCs.Abstractions", refs);
        Assert.DoesNotContain("ImgCs.Core", refs);
        AssertNoForbiddenRefs(refs, CodecAssemblies);
        Assert.Equal(2, refs.Length);
    }

    [Fact]
    public void CoreAndCodecs_DoNotReferenceImaging()
    {
        Assert.DoesNotContain("ImgCs.Imaging", ProjectReferences("src/ImgCs.Core/ImgCs.Core.csproj"));
        foreach (var codec in CodecAssemblies)
        {
            Assert.DoesNotContain("ImgCs.Imaging", ProjectReferences($"src/{codec}/{codec}.csproj"));
        }
    }

    [Fact]
    public void EachCodec_DoesNotReferenceTestOrBench()
    {
        foreach (var codec in CodecAssemblies)
        {
            var refs = ProjectReferences($"src/{codec}/{codec}.csproj");
            AssertNoForbiddenRefs(refs, ["ImgCs.TestKit", "ImgCs.Tests", "ImgCs.ArchitectureTests", "ImgCs.Benchmarks"]);
        }
    }

    private static string[] ProjectReferences(string projectPath)
    {
        var full = Path.Combine(RepoRoot, projectPath);
        Assert.True(File.Exists(full), $"找不到工程文件：{full}");
        var content = File.ReadAllText(full);

        // 取 ProjectReference 的 Include 属性，去掉可能的前导反斜杠与目录，得到程序集名。
        var refs = Regex.Matches(content, @"ProjectReference\s+Include=""(?<path>[^""]+?\.csproj)""")
            .Select(m => Path.GetFileNameWithoutExtension(m.Groups["path"].Value))
            .Distinct()
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        Assert.All(refs, name => Assert.True(name.StartsWith("ImgCs"), $"未知的项目引用：{name}"));
        return refs;
    }

    private static void AssertNoForbiddenRefs(IEnumerable<string> refs, IEnumerable<string> forbidden)
    {
        var hits = refs.Intersect(forbidden).ToArray();
        Assert.True(hits.Length == 0, $"不允许出现的引用：{string.Join(", ", hits)}");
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
