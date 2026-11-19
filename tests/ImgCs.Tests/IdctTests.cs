using ImgCs.Codecs.Jpeg.Kernels;
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Jpeg")]
[Trait("Category", "jpeg")]
public class IdctTests
{
    private static int[] NewScratch() => new int[64];

    [Fact]
    public void DcOnly_EqualsDcOverEight()
    {
        // 规范恒等式：DC-only 块的像素值等于 DC/8（再加电平偏移）。
        var coefficients = new int[64];
        coefficients[0] = 800;
        var scratch = NewScratch();
        Span<byte> output = stackalloc byte[64];

        Idct.TransformScalar(coefficients, scratch, output, 0, 8);

        for (var i = 0; i < 64; i++)
        {
            Assert.Equal(228, output[i]); // 800/8 = 100, +128
        }
    }

    [Fact]
    public void DcOnly_NegativeDc_ClampsToBlack()
    {
        var coefficients = new int[64];
        coefficients[0] = -4096;
        var scratch = NewScratch();
        Span<byte> output = stackalloc byte[64];

        Idct.TransformScalar(coefficients, scratch, output, 0, 8);

        for (var i = 0; i < 64; i++) Assert.Equal(0, output[i]);
    }

    [Fact]
    public void ForwardDctVector256_MatchesScalar()
    {
        var quant = new byte[64];
        for (var i = 0; i < 64; i++) quant[i] = (byte)(1 + i % 17);
        var random = new Random(31);
        for (var trial = 0; trial < 16; trial++)
        {
            var block = new int[64];
            for (var i = 0; i < 64; i++) block[i] = random.Next(-128, 128);
            var scalar = (int[])block.Clone();
            var vector = (int[])block.Clone();
            ForwardDct.TransformScalar(scalar, new int[128], quant);
            ForwardDct.TransformVector256(vector, new int[128], quant);
            Assert.Equal(scalar, vector);
        }
    }

    [Fact]
    public void AllThreeTiers_ProduceIdenticalBytes()
    {
        var random = new Random(12345);
        for (var block = 0; block < 200; block++)
        {
            var coefficients = new int[64];
            for (var i = 0; i < 64; i++) coefficients[i] = random.Next(-1024, 1024);

            var scalarOutput = new byte[64];
            var vector128Output = new byte[64];
            var vector256Output = new byte[64];

            Idct.TransformScalar(coefficients, NewScratch(), scalarOutput, 0, 8);
            Idct.TransformVector128(coefficients, NewScratch(), vector128Output, 0, 8);
            Idct.TransformVector256(coefficients, NewScratch(), vector256Output, 0, 8);

            Assert.Equal(scalarOutput, vector256Output);
            Assert.Equal(scalarOutput, vector128Output);
        }
    }

    [Fact]
    public void BatchAllTiers_ProduceIdenticalBytes()
    {
        var random = new Random(999);
        var coefficients = new int[8 * 64];
        for (var i = 0; i < coefficients.Length; i++) coefficients[i] = random.Next(-1024, 1024);

        var scalar = new byte[8 * 8 * 8];
        var vector128 = new byte[8 * 8 * 8];
        var vector256 = new byte[8 * 8 * 8];

        Idct.TransformBatch8Scalar(coefficients, 64, new int[512], scalar, 0, 64, 8);
        Idct.TransformBatch8Vector128(coefficients, 64, new int[512], vector128, 0, 64, 8);
        Idct.TransformBatch8Vector256(coefficients, 64, new int[512], vector256, 0, 64, 8);

        Assert.True(scalar.AsSpan().SequenceEqual(vector128), "标量与 Vector128 不一致");
        Assert.True(scalar.AsSpan().SequenceEqual(vector256), "标量与 Vector256 不一致");
    }

    [Fact]
    public void Batch_MatchesSingleBlockPath()
    {
        var random = new Random(4242);
        var coefficients = new int[8 * 64];
        for (var i = 0; i < coefficients.Length; i++) coefficients[i] = random.Next(-512, 512);

        var scalarBatch = new byte[8 * 8 * 8];
        Idct.TransformBatch8Scalar(coefficients, 64, new int[512], scalarBatch, 0, 64, 8);

        var single = new byte[8 * 8 * 8];
        var scratch = NewScratch();
        for (var block = 0; block < 8; block++)
        {
            Idct.TransformScalar(coefficients.AsSpan(block * 64, 64), scratch, single, block * 8, 64);
        }

        Assert.Equal(single, scalarBatch);
    }

    [Fact]
    public void MatchesDoubleReference_WithinIntegerRoundingFloor()
    {
        // 一致性流程（ISO/IEC 23002-1）：2000 个随机块对比双精度参考。
        // 整数输出路径的理论下界是舍入误差 RMS = 1/√12 ≈ 0.289，任何整数 IDCT 都无法低于它；
        // 因此判定用「峰值 ≤ 1 LSB + 平均 RMS ≤ 0.5 + 平均绝对误差 ≤ 0.5」，
        // 0.015 级的均方判据只对不落整数的浮点路径有意义（记录在 docs/decisions/ADR-005）。
        var random = new Random(20261119);
        var coefficients = new int[64];
        var reference = new byte[64];
        var actual = new byte[64];
        var scratch = NewScratch();

        double rmsSum = 0;
        double absoluteSum = 0;
        var peak = 0;
        const int Blocks = 2000;

        for (var block = 0; block < Blocks; block++)
        {
            for (var i = 0; i < 64; i++)
            {
                // 量化后系数范围：DC 较大，AC 随频率衰减。
                var magnitude = i == 0 ? 1024 : Math.Max(2, 512 / (1 + i / 4));
                coefficients[i] = random.Next(-magnitude, magnitude + 1);
            }

            ReferenceIdct.Transform(coefficients, reference);
            Idct.TransformScalar(coefficients, scratch, actual, 0, 8);

            double squareSum = 0;
            for (var i = 0; i < 64; i++)
            {
                var diff = reference[i] - actual[i];
                var absolute = Math.Abs(diff);
                if (absolute > peak) peak = absolute;
                squareSum += diff * diff;
                absoluteSum += absolute;
            }

            rmsSum += Math.Sqrt(squareSum / 64);
        }

        var meanRms = rmsSum / Blocks;
        var meanAbsolute = absoluteSum / (Blocks * 64);
        Assert.True(peak <= 1, $"峰值误差 {peak} 超过 1 LSB");
        Assert.True(meanRms <= 0.5, $"平均 RMS 误差 {meanRms:F4} 超过整数舍入下界容差 0.5");
        Assert.True(meanAbsolute <= 0.5, $"平均绝对误差 {meanAbsolute:F4} 超过 0.5");
    }
}
