// 亮度采样三档一致性：标量 / 256 位 / 128 位满宽输出逐字节一致（编码产物不变的前提）。
using System.Runtime.Intrinsics.X86;
using ImgCs.Codecs.Jpeg.Kernels;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Jpeg")]
public class JpegLumaSampleTests
{
    [Theory]
    [InlineData(8)]
    [InlineData(32)]
    [InlineData(1920)]
    public void SampleBlock_TiersMatch(int width)
    {
        var random = new Random(29);
        var height = 16;
        var stride = width * 4;
        var rgba = new byte[stride * height];
        random.NextBytes(rgba);

        var scalar = new int[64];
        var vector = new int[64];
        var narrow = new int[64];
        for (var y = 0; y < height; y += 8)
        {
            for (var x = 0; x < width; x += 8)
            {
                var offset = y * stride + x * 4;
                Array.Clear(scalar);
                Array.Clear(vector);
                Array.Clear(narrow);
                LumaSample.SampleBlock(rgba.AsSpan(offset), stride, scalar);
                LumaSample.SampleBlockVector128(rgba.AsSpan(offset), stride, vector);
                Assert.Equal(scalar, vector);

                if (Sse41.IsSupported)
                {
                    LumaSample.SampleBlockVector128Narrow(rgba.AsSpan(offset), stride, narrow);
                    Assert.Equal(scalar, narrow);
                }
            }
        }
    }

    [Fact]
    public void SampleBlock_ExtremesMatchFormula()
    {
        var stride = 8 * 4;
        var rgba = new byte[stride * 8];
        for (var i = 0; i < rgba.Length; i += 4)
        {
            rgba[i] = 255;
            rgba[i + 1] = 0;
            rgba[i + 2] = 0;
            rgba[i + 3] = 255;
        }

        var scalar = new int[64];
        var vector = new int[64];
        LumaSample.SampleBlock(rgba, stride, scalar);
        LumaSample.SampleBlockVector128(rgba, stride, vector);

        // 纯红：Y = (19595*255 + 32768) >> 16 = 76，减 128 后为 -52
        Assert.All(scalar, value => Assert.Equal(-52, value));
        Assert.Equal(scalar, vector);

        if (Sse41.IsSupported)
        {
            var narrow = new int[64];
            LumaSample.SampleBlockVector128Narrow(rgba, stride, narrow);
            Assert.Equal(scalar, narrow);
        }
    }

    /// <summary>生产入口必须与标量逐值一致（2026-11-26 起走 128 位满宽版）。</summary>
    [Fact]
    public void SampleBlockAuto_MatchesScalar()
    {
        var random = new Random(31);
        var width = 64;
        var stride = width * 4;
        var rgba = new byte[stride * 8];
        random.NextBytes(rgba);

        var scalar = new int[64];
        var auto = new int[64];
        LumaSample.SampleBlock(rgba, stride, scalar);
        LumaSample.SampleBlockAuto(rgba, stride, auto);
        Assert.Equal(scalar, auto);
    }
}
