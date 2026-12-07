// 色度采样三档一致性：标量与 Vector128 输出逐字节一致（2×2 降采样，Cb 与 Cr 两路）。
using ImgCs.Codecs.Jpeg.Kernels;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Jpeg")]
public class JpegChromaSampleTests
{
    [Theory]
    [InlineData(16)]
    [InlineData(32)]
    [InlineData(1920)]
    public void SampleBlock_TiersMatch(int width)
    {
        var random = new Random(31);
        var height = 32;
        var stride = width * 4;
        var rgba = new byte[stride * height];
        random.NextBytes(rgba);

        var scalar = new int[64];
        var vector = new int[64];
        for (var y = 0; y + 16 <= height; y += 16)
        {
            for (var x = 0; x + 16 <= width; x += 16)
            {
                var offset = y * stride + x * 4;
                foreach (var isCr in new[] { false, true })
                {
                    Array.Clear(scalar);
                    Array.Clear(vector);
                    ChromaSample.SampleBlock(rgba.AsSpan(offset), stride, scalar, isCr);
                    ChromaSample.SampleBlockVector128(rgba.AsSpan(offset), stride, vector, isCr);
                    Assert.Equal(scalar, vector);
                }
            }
        }
    }

    [Theory]
    [InlineData(8)]
    [InlineData(64)]
    [InlineData(1920)]
    public void SampleBlock444_TiersMatch(int width)
    {
        var random = new Random(37);
        var height = 16;
        var stride = width * 4;
        var rgba = new byte[stride * height];
        random.NextBytes(rgba);

        var scalar = new int[64];
        var vector = new int[64];
        for (var y = 0; y + 8 <= height; y += 8)
        {
            for (var x = 0; x + 8 <= width; x += 8)
            {
                var offset = (y * stride) + (x * 4);
                foreach (var isCr in new[] { false, true })
                {
                    Array.Clear(scalar);
                    Array.Clear(vector);
                    ChromaSample.SampleBlock444(rgba.AsSpan(offset), stride, scalar, isCr);
                    ChromaSample.SampleBlock444Vector128(rgba.AsSpan(offset), stride, vector, isCr);
                    Assert.Equal(scalar, vector);
                }
            }
        }
    }

    [Theory]
    [InlineData(8)]
    [InlineData(64)]
    [InlineData(1920)]
    public void SampleBlock444_PortableTiersMatch(int width)
    {
        // 强制 Vector128 路径（ARM64 与无 AVX2 的 x64 走它），与标量逐值一致。
        var random = new Random(41);
        var height = 16;
        var stride = width * 4;
        var rgba = new byte[stride * height];
        random.NextBytes(rgba);

        var scalar = new int[64];
        var portable = new int[64];
        try
        {
            ChromaSample.ForceVector128 = true;
            for (var y = 0; y + 8 <= height; y += 8)
            {
                for (var x = 0; x + 8 <= width; x += 8)
                {
                    var offset = (y * stride) + (x * 4);
                    foreach (var isCr in new[] { false, true })
                    {
                        Array.Clear(scalar);
                        Array.Clear(portable);
                        ChromaSample.SampleBlock444(rgba.AsSpan(offset), stride, scalar, isCr);
                        ChromaSample.SampleBlock444Vector128(rgba.AsSpan(offset), stride, portable, isCr);
                        Assert.Equal(scalar, portable);
                    }
                }
            }
        }
        finally
        {
            ChromaSample.ForceVector128 = false;
        }
    }

    [Fact]
    public void SampleBlock_ExtremesMatchFormula()
    {
        // 纯红 2×2：Cb = (-11056*255 + 8421376) >> 16 = 85，Cr = (32768*255 + 8421376) >> 16 = 256
        var stride = 16 * 4;
        var rgba = new byte[stride * 16];
        for (var i = 0; i < rgba.Length; i += 4)
        {
            rgba[i] = 255;
            rgba[i + 3] = 255;
        }

        var cb = new int[64];
        var cr = new int[64];
        ChromaSample.SampleBlock(rgba, stride, cb, false);
        ChromaSample.SampleBlock(rgba, stride, cr, true);
        var cbv = new int[64];
        var crv = new int[64];
        ChromaSample.SampleBlockVector128(rgba, stride, cbv, false);
        ChromaSample.SampleBlockVector128(rgba, stride, crv, true);

        Assert.All(cb, value => Assert.Equal(85 - 128, value));
        Assert.All(cr, value => Assert.Equal(256 - 128, value));
        Assert.Equal(cb, cbv);
        Assert.Equal(cr, crv);
    }
}
