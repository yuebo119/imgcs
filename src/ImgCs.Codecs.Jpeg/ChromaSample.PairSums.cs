// 色度采样的成对求和辅助：x64 走 phaddd，ARM64 走通用等价实现。
// 从 Kernels/ChromaSample.cs 拆出（file-size 门禁），逻辑不变。
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace ImgCs.Codecs.Jpeg.Kernels;

internal static partial class ChromaSample
{
    /// <summary>诊断：强制 4:4:4 采样走 Vector128 路径（本地验证 ARM 通用路径用）。</summary>
    internal static bool ForceVector128;

    /// <summary>
    /// 两组各 4 个采样的相邻两两相加，输出 [a0+a1, a2+a3, b0+b1, b2+b3]。
    /// x64 有 SSSE3 时用一条 phaddd；ARM64 无该指令的公开映射，用两次 shuffle+add
    /// 加一次按 lane 掩码选择实现，语义等价（5000 次随机对拍零失配）。
    /// </summary>
    private static Vector128<int> PairSums(Vector128<int> first, Vector128<int> second) =>
        Ssse3.IsSupported
            ? Ssse3.HorizontalAdd(first, second)
            : PairSumsPortable(first, second);

    private static Vector128<int> PairSumsPortable(Vector128<int> first, Vector128<int> second)
    {
        var swap = Vector128.Create(1, 0, 3, 2);
        var even = Vector128.Create(0, 2, 0, 2);
        var pickFirst = Vector128.Create(-1, -1, 0, 0);
        var pairedFirst = Vector128.Add(first, Vector128.Shuffle(first, swap));
        var pairedSecond = Vector128.Add(second, Vector128.Shuffle(second, swap));
        return Vector128.ConditionalSelect(
            pickFirst,
            Vector128.Shuffle(pairedFirst, even),
            Vector128.Shuffle(pairedSecond, even));
    }
}
