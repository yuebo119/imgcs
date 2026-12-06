using System.Text.RegularExpressions;
using ImgCs;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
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
    public void Core_ReferencesOnlyAbstractions()
    {
        var refs = ProjectReferences("src/ImgCs.Core/ImgCs.Core.csproj");
        Assert.Equal(["ImgCs.Abstractions"], refs);
    }

    /// <summary>ADR-027：原语层并入 Abstractions 后，其类型必须保持 internal（对外仅经 InternalsVisibleTo）。</summary>
    [Fact]
    public void Abstractions_PrimitivesTypesAreInternal()
    {
        var assembly = typeof(PixelFormat).Assembly;
        var offenders = assembly.GetTypes()
            .Where(type => type.Namespace is not null
                           && type.Namespace.StartsWith("ImgCs.Primitives", StringComparison.Ordinal))
            .Where(type => type.IsPublic || type.IsNestedPublic)
            .Select(type => type.FullName!)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        Assert.True(offenders.Length == 0,
            $"ImgCs.Primitives.* 命名空间应全部 internal，发现 public 类型：{string.Join(", ", offenders)}");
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
        var offenders = PublicTypeOffenders("src/ImgCs.Core");
        Assert.True(offenders.Count == 0, $"ImgCs.Core 应为 internal-only（对外仅经 InternalsVisibleTo），发现 public 类型：{string.Join(", ", offenders)}");
    }

    [Fact]
    public void Imaging_ReferencesAbstractionsOnly()
    {
        var refs = ProjectReferences("src/ImgCs.Imaging/ImgCs.Imaging.csproj");
        // ADR-017：Imaging 不再引用 Core，消费者不会连带引入编解码代码；
        // ADR-027：原语层并入 Abstractions 后只剩一个引用。
        Assert.Equal(["ImgCs.Abstractions"], refs);
        Assert.DoesNotContain("ImgCs.Core", refs);
        AssertNoForbiddenRefs(refs, CodecAssemblies);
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

    /// <summary>
    /// SIMD 指令调用必须有能力守卫（NFR-04 跨平台）：非 private 方法内出现
    /// Sse2./Avx2./Ssse3. 等硬件指令调用时，方法体内须有 SimdCaps 或 IsSupported 判断，
    /// 或所在类型声明了 IsSupported 属性（IsSupported 模式，由调用方判定）。
    /// private 方法豁免：约定 private SIMD helper 只能由已守卫的调用方进入。
    /// </summary>
    [Fact]
    public void SimdCalls_AreGuardedByCapabilityOrIsSupported()
    {
        // 判据按方法粒度，不按类型：一个类型里某个方法带守卫不能掩护同类型其他方法。
        // 2026-12-06 CI 首跑 arm64 暴露过类型级掩护导致的漏报（同类型的 X86 内核在
        // ARM64 上抛 PlatformNotSupportedException，本测试却通过）。
        // 三个放行条件：① 类型显式暴露 IsSupported 能力属性（调用方按能力分派，如 IdctVector）；
        // ② 方法自身引用 SimdCaps/IsSupported；③ 被放行方法直接调用（分派器 → 实现方法、
        // 入口守卫 → 私有 helper），沿调用边求闭包。
        var byType = new Dictionary<string, List<TypeDeclarationSyntax>>(StringComparer.Ordinal);
        foreach (var file in SourceFiles("src"))
        {
            foreach (var type in ParseFile(file).DescendantNodes().OfType<TypeDeclarationSyntax>())
            {
                var types = byType.GetValueOrDefault(type.Identifier.Text);
                if (types is null) byType[type.Identifier.Text] = types = [];
                types.Add(type);
            }
        }

        var offenders = new List<string>();
        foreach (var (typeName, types) in byType)
        {
            var methods = types.SelectMany(t => t.DescendantNodes().OfType<MethodDeclarationSyntax>()).ToArray();
            var simdMethods = methods
                .Where(m => m.DescendantNodes().OfType<MemberAccessExpressionSyntax>().Any(IsSimdInstructionCall))
                .ToArray();
            if (simdMethods.Length == 0) continue;

            if (types.SelectMany(t => t.Members).OfType<PropertyDeclarationSyntax>()
                .Any(p => p.Identifier.Text == "IsSupported"))
            {
                continue;
            }

            var allowed = new HashSet<string>(
                methods.Where(IsGuarded).Select(m => m.Identifier.Text), StringComparer.Ordinal);
            bool grown;
            do
            {
                grown = false;
                foreach (var method in simdMethods)
                {
                    if (allowed.Contains(method.Identifier.Text)) continue;
                    var name = method.Identifier.Text;
                    if (methods.Where(m => allowed.Contains(m.Identifier.Text))
                        .Any(m => m.ToString().Contains(name + "(", StringComparison.Ordinal)))
                    {
                        allowed.Add(name);
                        grown = true;
                    }
                }
            }
            while (grown);

            foreach (var method in simdMethods)
            {
                if (allowed.Contains(method.Identifier.Text)) continue;
                offenders.Add($"{typeName}.{method.Identifier.Text}");
            }
        }

        Assert.True(offenders.Count == 0,
            $"SIMD 指令调用缺少 SimdCaps/IsSupported 守卫：{string.Join(", ", offenders)}");
    }

    private static readonly CSharpParseOptions ParseOptions = new(LanguageVersion.Preview);

    private static readonly HashSet<string> SimdClasses =
    [
        "Sse", "Sse2", "Sse3", "Ssse3", "Sse41", "Sse42",
        "Avx", "Avx2", "Avx512F", "Avx512BW", "Bmi1", "Bmi2", "Popcnt", "Lzcnt", "Pclmulqdq",
    ];

    private static IEnumerable<string> SourceFiles(string relativeDir) =>
        Directory.EnumerateFiles(Path.Combine(RepoRoot, relativeDir), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                        && !f.EndsWith("AssemblyInfo.cs", StringComparison.Ordinal));

    private static SyntaxNode ParseFile(string path) =>
        CSharpSyntaxTree.ParseText(File.ReadAllText(path), ParseOptions).GetRoot();

    // 语法树判据（O-22）：注释与字符串里的 "public class" 不产生声明节点，天然不误报。
    private static List<string> PublicTypeOffenders(string relativeDir)
    {
        var offenders = new List<string>();
        foreach (var file in SourceFiles(relativeDir))
        {
            var root = ParseFile(file);
            foreach (var declaration in root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>())
            {
                if (!declaration.Modifiers.Any(SyntaxKind.PublicKeyword)) continue;
                // 嵌套 public 类型只有在所有外层类型也 public 时才对外可见。
                var visible = declaration.Ancestors().OfType<BaseTypeDeclarationSyntax>()
                    .All(outer => outer.Modifiers.Any(SyntaxKind.PublicKeyword));
                if (visible) offenders.Add($"{Path.GetFileName(file)}:{declaration.Identifier.Text}");
            }
        }

        return offenders;
    }

    private static bool IsSimdInstructionCall(MemberAccessExpressionSyntax access)
    {
        var typeName = access.Expression switch
        {
            IdentifierNameSyntax id => id.Identifier.Text,
            // System.Runtime.Intrinsics.X86.Avx2.Shuffle(...) 的 Expression 是限定名。
            MemberAccessExpressionSyntax outer => outer.Name.Identifier.Text,
            _ => null,
        };
        return typeName is not null
               && SimdClasses.Contains(typeName)
               && access.Name.Identifier.Text != "IsSupported";
    }

    private static bool IsGuarded(SyntaxNode node) =>
        node.DescendantNodes().OfType<IdentifierNameSyntax>()
            .Any(id => id.Identifier.Text is "IsSupported" or "SimdCaps");

    private static string[] ProjectReferences(string projectPath)
    {
        var full = Path.Combine(RepoRoot, projectPath);
        Assert.True(File.Exists(full), $"找不到工程文件：{full}");
        var content = File.ReadAllText(full);

        // 取 ProjectReference 的 Include 属性，去掉可能的前导反斜杠与目录，得到程序集名。
        // csproj 里的路径是 Windows 风格反斜杠：先统一为正斜杠再取文件名，否则 Linux 上
        // Path.GetFileNameWithoutExtension 会把整串当文件名（7 个依赖方向测试在 CI 上因此失败）。
        var refs = Regex.Matches(content, @"ProjectReference\s+Include=""(?<path>[^""]+?\.csproj)""")
            .Select(m => Path.GetFileNameWithoutExtension(m.Groups["path"].Value.Replace('\\', '/')))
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
