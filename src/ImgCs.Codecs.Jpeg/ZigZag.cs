using System.Runtime.CompilerServices;

namespace ImgCs.Codecs.Jpeg;

/// <summary>Zigzag 顺序到自然顺序的映射（T.81 Figure A.6）。</summary>
internal static class ZigZag
{
    /// <summary>
    /// zigzag 序 → natural 序索引。ReadOnlySpan 常量形态（2026-11-29 优化）：
    /// JIT 把属性体内的集合表达式折叠为 RVA 静态数据，索引访问编译期化为立即数，
    /// 消掉 byte[] 的运行时 load（热路径每符号一次）。调用方形态不变（ToNatural[i]）。
    /// AggressiveInlining（同日，汇编级简化）：JitDisasm 显示 getter 未内联，progressive
    /// 精修段每符号一次 call。
    /// </summary>
    public static ReadOnlySpan<byte> ToNatural
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get =>
        [
        0, 1, 8, 16, 9, 2, 3, 10,
        17, 24, 32, 25, 18, 11, 4, 5,
        12, 19, 26, 33, 40, 48, 41, 34,
        27, 20, 13, 6, 7, 14, 21, 28,
        35, 42, 49, 56, 57, 50, 43, 36,
        29, 22, 15, 23, 30, 37, 44, 51,
        58, 59, 52, 45, 38, 31, 39, 46,
        53, 60, 61, 54, 47, 55, 62, 63,
    ];
    }
}
