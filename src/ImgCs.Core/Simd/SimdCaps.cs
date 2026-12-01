using System.Runtime.Intrinsics;

namespace ImgCs.Core.Simd;

/// <summary>
/// 运行时 SIMD 能力的只读快照。热循环只读静态只读字段，不缓存可变的 JIT 常量，
/// 也不新增 AVX-512 档位；是否启用某一宽度仍由具体内核按负载决定。
/// </summary>
internal static class SimdCaps
{
    public static readonly bool Vector128Accelerated = Vector128.IsHardwareAccelerated;
    public static readonly bool Vector256Accelerated = Vector256.IsHardwareAccelerated;
    public static readonly bool Avx2 = System.Runtime.Intrinsics.X86.Avx2.IsSupported;
    public static readonly bool Ssse3 = System.Runtime.Intrinsics.X86.Ssse3.IsSupported;
    public static readonly bool Sse41 = System.Runtime.Intrinsics.X86.Sse41.IsSupported;
    public static readonly bool Pclmulqdq = System.Runtime.Intrinsics.X86.Pclmulqdq.IsSupported;
}
