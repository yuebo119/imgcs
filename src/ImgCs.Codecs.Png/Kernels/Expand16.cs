// kernel: png.expand16
// falsified: BL-144
// 16 位展开内核（BL-144 极致形态）：ushort 批量装载 + 定点归一化 + 通道交错。
//
// 归一化 (v*255+32767)/65535 的除法改移位形式 (n + (n>>16) + 1) >> 16：
// 对全部 65536 个输入与整数除法精确等价（测试覆盖全值域），单像素由 1 次 64 位除法
// 降为 3 次移位/加法。装载按 8 像素批 bswap（Ssse3.Shuffle），通道交错用 pshufb。
// 尾像素由调用方走标量路径（返回已处理像素数）。
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;

namespace ImgCs.Codecs.Png.Kernels;

internal static class Expand16
{
    private static readonly Vector128<byte> Bswap = Vector128.Create(
        (byte)1, 0, 3, 2, 5, 4, 7, 6, 9, 8, 11, 10, 13, 12, 15, 14);

    private static readonly Vector128<int> Mul255 = Vector128.Create(255);
    private static readonly Vector128<int> Bias = Vector128.Create(32767);
    private static readonly Vector128<int> One = Vector128.Create(1);

    // RGB48: buf(24 B) → RGBA(16 B) 两次：像素 0-3 从 buf 0..11，像素 4-7 从 buf 4..15（第二向量）
    private static readonly Vector128<byte> RgbShuffle0 = Vector128.Create(
        (byte)0, 1, 2, 0x80, 3, 4, 5, 0x80, 6, 7, 8, 0x80, 9, 10, 11, 0x80);
    private static readonly Vector128<byte> RgbShuffle1 = Vector128.Create(
        (byte)4, 5, 6, 0x80, 7, 8, 9, 0x80, 10, 11, 12, 0x80, 13, 14, 15, 0x80);
    private static readonly Vector128<uint> AlphaByte = Vector128.Create(0xFF000000u);

    // Gray16: 灰度 byte(0..7) 与常数 255（拼接后的高 128 位，索引 8）
    private static readonly Vector128<byte> GrayShuffle0 = Vector128.Create(
        (byte)0, 0, 0, 0x80, 1, 1, 1, 0x80, 2, 2, 2, 0x80, 3, 3, 3, 0x80);
    private static readonly Vector128<byte> GrayShuffle1 = Vector128.Create(
        (byte)4, 4, 4, 0x80, 5, 5, 5, 0x80, 6, 6, 6, 0x80, 7, 7, 7, 0x80);

    /// <summary>RGB48 行展开为 RGBA8。返回已处理像素数（8 的倍数），尾像素由调用方处理。</summary>
    public static int Rgb48ToRgba(ReadOnlySpan<byte> source, int width, Span<byte> destination)
    {
        // 通用 Vector128.Shuffle 在 x64 映射 pshufb、ARM64 映射 tbl，0x80 索引两者都清零；
        // 无 SSSE3 的 x64 与无 AdvSimd 的平台保持标量回退。
        if (!Vector128.IsHardwareAccelerated || (!Ssse3.IsSupported && !AdvSimd.IsSupported)) return 0;
        Span<byte> rgb = stackalloc byte[24];
        ref var srcRef = ref MemoryMarshal.GetReference(source);
        ref var dstRef = ref MemoryMarshal.GetReference(destination);
        var i = 0;
        for (; i + 8 <= width; i += 8)
        {
            var s = i * 6;
            var a = Vector128.Shuffle(Vector128.LoadUnsafe(ref srcRef, (nuint)s), Bswap);
            var b = Vector128.Shuffle(Vector128.LoadUnsafe(ref srcRef, (nuint)(s + 16)), Bswap);
            var c = Vector128.Shuffle(Vector128.LoadUnsafe(ref srcRef, (nuint)(s + 32)), Bswap);
            Normalize8(a.AsUInt16(), rgb[..8]);
            Normalize8(b.AsUInt16(), rgb[8..16]);
            Normalize8(c.AsUInt16(), rgb[16..24]);

            ref var rgbRef = ref MemoryMarshal.GetReference(rgb);
            var lo = Vector128.LoadUnsafe(ref rgbRef, 0);
            var hi = Vector128.LoadUnsafe(ref rgbRef, 8);
            Vector128.StoreUnsafe(Vector128.BitwiseOr(Vector128.Shuffle(lo, RgbShuffle0), AlphaByte.AsByte()), ref dstRef, (nuint)(i * 4));
            Vector128.StoreUnsafe(Vector128.BitwiseOr(Vector128.Shuffle(hi, RgbShuffle1), AlphaByte.AsByte()), ref dstRef, (nuint)(i * 4 + 16));
        }

        return i;
    }

    /// <summary>Gray16 行展开为 RGBA8。返回已处理像素数（8 的倍数）。</summary>
    public static int Gray16ToRgba(ReadOnlySpan<byte> source, int width, Span<byte> destination)
    {
        if (!Vector128.IsHardwareAccelerated || (!Ssse3.IsSupported && !AdvSimd.IsSupported)) return 0;
        Span<byte> gray = stackalloc byte[16];
        ref var srcRef = ref MemoryMarshal.GetReference(source);
        ref var dstRef = ref MemoryMarshal.GetReference(destination);
        var i = 0;
        for (; i + 8 <= width; i += 8)
        {
            var raw = Vector128.Shuffle(Vector128.LoadUnsafe(ref srcRef, (nuint)(i * 2)), Bswap);
            Normalize8(raw.AsUInt16(), gray[..8]);
            var packed = Vector128.LoadUnsafe(ref MemoryMarshal.GetReference(gray), 0);
            Vector128.StoreUnsafe(
                Vector128.BitwiseOr(Vector128.Shuffle(packed, GrayShuffle0), AlphaByte.AsByte()), ref dstRef, (nuint)(i * 4));
            Vector128.StoreUnsafe(
                Vector128.BitwiseOr(Vector128.Shuffle(packed, GrayShuffle1), AlphaByte.AsByte()), ref dstRef, (nuint)(i * 4 + 16));
        }

        return i;
    }

    /// <summary>8 个 ushort 归一化到 8 个字节（(v*255+32767)/65535 的移位等价式）。</summary>
    private static void Normalize8(Vector128<ushort> value, Span<byte> destination)
    {
        var lo = Vector128.WidenLower(value).AsInt32();
        var hi = Vector128.WidenUpper(value).AsInt32();
        var loQ = Divide65535(lo * Mul255 + Bias);
        var hiQ = Divide65535(hi * Mul255 + Bias);
        var packed16 = Vector128.Narrow(loQ, hiQ);
        var packed8 = Vector128.Narrow(packed16.AsUInt16(), packed16.AsUInt16());
        Vector64.StoreUnsafe(packed8.GetLower(), ref MemoryMarshal.GetReference(destination));
    }

    /// <summary>n / 65535（n ≥ 0 且 n &lt; 2^25）：(n + (n&gt;&gt;16) + 1) &gt;&gt; 16，对全值域精确。</summary>
    private static Vector128<int> Divide65535(Vector128<int> n) =>
        (n + Vector128.ShiftRightLogical(n, 16) + One) >> 16;
}
