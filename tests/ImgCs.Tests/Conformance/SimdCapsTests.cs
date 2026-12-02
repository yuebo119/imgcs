using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using ImgCs.Core.Simd;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Core")]
public class SimdCapsTests
{
    [Fact]
    public void Capabilities_MatchRuntimeIntrinsics()
    {
        Assert.Equal(Vector128.IsHardwareAccelerated, SimdCaps.Vector128Accelerated);
        Assert.Equal(Vector256.IsHardwareAccelerated, SimdCaps.Vector256Accelerated);
        Assert.Equal(Avx2.IsSupported, SimdCaps.Avx2);
        Assert.Equal(Ssse3.IsSupported, SimdCaps.Ssse3);
        Assert.Equal(Sse41.IsSupported, SimdCaps.Sse41);
        Assert.Equal(Pclmulqdq.IsSupported, SimdCaps.Pclmulqdq);
    }
}
