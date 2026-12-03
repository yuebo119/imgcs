// 跨平台确定性（NFR-06 / FR-P-04）：权重推导不使用平台 libm，SinPi 为确定性实现；
// 并锁定 Lanczos 重采样在同输入下逐字节可复现。精度以 Math.Sin 为 oracle（本机）验证。
using ImgCs.Imaging;
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Conformance")]
public class ResamplerDeterminismTests
{
    [Fact]
    public void SinPi_MatchesMathSin_WithinPolynomialError()
    {
        // 覆盖权重推导用到的 [0, 3) 区间；13 阶 Taylor 在 [0, π/2] 的截断误差优于 1e-9。
        for (var i = 0; i <= 3000; i++)
        {
            var x = i * 0.001;
            var expected = Math.Sin(Math.PI * x);
            var actual = Resampler.SinPi(x);
            Assert.True(Math.Abs(expected - actual) <= 1e-9, $"x={x:F3} expected={expected:R} actual={actual:R}");
        }
    }

    [Theory]
    [InlineData(ResamplerKind.Lanczos2)]
    [InlineData(ResamplerKind.Lanczos3)]
    public void LanczosResize_IsByteDeterministic(ResamplerKind kind)
    {
        const int sourceWidth = 64;
        const int sourceHeight = 48;
        const int destinationWidth = 23;
        const int destinationHeight = 17;
        var source = TestCorpus.Build(TestCorpusProfile.Gradient, sourceWidth, sourceHeight, 21);
        var first = new byte[destinationWidth * destinationHeight * 4];
        var second = new byte[destinationWidth * destinationHeight * 4];

        Assert.True(ImageOps.Resize(
            source, sourceWidth, sourceHeight, sourceWidth * 4,
            first, destinationWidth, destinationHeight, destinationWidth * 4,
            new ResizeOptions { Resampler = kind }, out var error), error.ToString());
        Assert.True(ImageOps.Resize(
            source, sourceWidth, sourceHeight, sourceWidth * 4,
            second, destinationWidth, destinationHeight, destinationWidth * 4,
            new ResizeOptions { Resampler = kind }, out error), error.ToString());

        Assert.Equal(first, second);
    }
}
