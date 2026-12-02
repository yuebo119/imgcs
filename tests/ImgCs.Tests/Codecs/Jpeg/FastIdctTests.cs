// 快速整数 IDCT（沙盒候选）与双精度参考的误差用例。
using ImgCs.Codecs.Jpeg.Kernels;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Jpeg")]
[Trait("Category", "jpeg")]
public class FastIdctTests
{
    [Fact]
    public void DcOnly_MatchesIdentity()
    {
        var coefficients = new int[64];
        coefficients[0] = 800;
        Span<byte> output = stackalloc byte[64];
        FastIdct.Transform(coefficients, new int[64], output, 0, 8);
        for (var i = 0; i < 64; i++) Assert.Equal(228, output[i]); // 800/8 + 128
    }

    [Fact]
    public void RandomBlocks_WithinThreeLsbOfFloatReference()
    {
        var random = new Random(4242);
        Span<byte> fast = stackalloc byte[64];
        for (var trial = 0; trial < 64; trial++)
        {
            var coefficients = new int[64];
            for (var i = 0; i < 64; i++) coefficients[i] = random.Next(-1024, 1024);
            coefficients[0] = random.Next(-2048, 2048);

            fast.Clear();
            FastIdct.Transform(coefficients, new int[64], fast, 0, 8);

            var reference = FloatReference(coefficients);
            var max = 0;
            for (var i = 0; i < 64; i++) max = Math.Max(max, Math.Abs(fast[i] - reference[i]));
            Assert.True(max <= 3, $"trial {trial} 最大误差 {max} LSB 超过 3");
        }
    }

    private static byte[] FloatReference(int[] coefficients)
    {
        var pixels = new byte[64];
        for (var y = 0; y < 8; y++)
        {
            for (var x = 0; x < 8; x++)
            {
                double sum = 0;
                for (var v = 0; v < 8; v++)
                {
                    for (var u = 0; u < 8; u++)
                    {
                        var cu = u == 0 ? 1 / Math.Sqrt(2) : 1.0;
                        var cv = v == 0 ? 1 / Math.Sqrt(2) : 1.0;
                        sum += cu * cv * coefficients[v * 8 + u]
                            * Math.Cos((2 * x + 1) * u * Math.PI / 16)
                            * Math.Cos((2 * y + 1) * v * Math.PI / 16);
                    }
                }

                var value = (int)Math.Round(0.25 * sum + 128, MidpointRounding.AwayFromZero);
                pixels[y * 8 + x] = (byte)Math.Clamp(value, 0, 255);
            }
        }

        return pixels;
    }
}
