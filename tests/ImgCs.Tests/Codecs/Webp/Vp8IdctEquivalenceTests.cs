// VP8 逆变换（RFC 6386 14.4）的向量路径与标量路径必须逐值一致：x64 走 SSE2 转置，
// 无 X86 的平台（ARM64）走标量回退。两条路径的差异会直接变成跨平台的解码结果差异。
// 2026-12-06 CI 首跑 arm64 暴露无守卫的 Sse2 调用后补的对拍（此前只在同平台内验证）。
using System.Runtime.Intrinsics.X86;
using ImgCs.Codecs.Webp.Vp8;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Webp")]
public class Vp8IdctEquivalenceTests
{
    [Fact]
    public void InverseDct_VectorMatchesScalar()
    {
        // 只有向量路径可用时对拍才有意义；ARM64 上两者都走标量。
        if (!Sse2.IsSupported) Assert.Skip("当前平台无 SSE2 向量路径");

        var random = new Random(0x1DCD);
        for (var iteration = 0; iteration < 500; iteration++)
        {
            var input = new int[16];
            for (var i = 0; i < 16; i++) input[i] = random.Next(short.MinValue, short.MaxValue + 1);

            var vector = new int[16];
            var scalar = new int[16];
            Vp8Decoder.InverseDct(input, vector);
            Vp8Decoder.InverseDctScalar(input, scalar);

            Assert.Equal(scalar, vector);
        }
    }
}
