// Resampler 的 SIMD 实现与标量参考的等价性（ADR-018）。
// 目的不是测「结果合理」，而是锁定「int32 累加与 long 累加逐字节一致」这个前提——
// ADR-018 风险表明确要求这条由测试锁定，不能只靠推理。
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Imaging")]
public class ResamplerSimdEquivalenceTests
{
    /// <summary>
    /// 标量参考实现：逐目标像素、逐通道 long 累加，与改造前的生产代码同形。
    /// 这里按同一定点语义（Q16 + 四舍五入 + clamp）复现，用于逐字节对拍。
    /// </summary>
    private static byte[] ScalarReference(
        byte[] source, int sourceWidth, int sourceHeight, int sourceStride,
        int destinationWidth, int destinationHeight, ImgCs.Imaging.ResamplerKind kind)
    {
        var table = BuildTable(sourceWidth, destinationWidth, kind);
        var tableY = BuildTable(sourceHeight, destinationHeight, kind);
        var intermediate = new byte[destinationWidth * sourceHeight * 4];
        for (var y = 0; y < sourceHeight; y++)
        {
            for (var x = 0; x < destinationWidth; x++)
            {
                long a0 = 0, a1 = 0, a2 = 0, a3 = 0;
                var offset = table.Offsets[x];
                for (var t = 0; t < table.Counts[x]; t++)
                {
                    var w = table.Weights[offset + t];
                    var p = (table.Starts[x] + t) * 4 + y * sourceStride;
                    a0 += (long)w * source[p];
                    a1 += (long)w * source[p + 1];
                    a2 += (long)w * source[p + 2];
                    a3 += (long)w * source[p + 3];
                }

                var q = (y * destinationWidth + x) * 4;
                intermediate[q] = Clamp(a0);
                intermediate[q + 1] = Clamp(a1);
                intermediate[q + 2] = Clamp(a2);
                intermediate[q + 3] = Clamp(a3);
            }
        }

        var destination = new byte[destinationWidth * destinationHeight * 4];
        var intermediateStride = destinationWidth * 4;
        for (var y = 0; y < destinationHeight; y++)
        {
            for (var x = 0; x < destinationWidth; x++)
            {
                long a0 = 0, a1 = 0, a2 = 0, a3 = 0;
                var offset = tableY.Offsets[y];
                for (var t = 0; t < tableY.Counts[y]; t++)
                {
                    var w = tableY.Weights[offset + t];
                    var p = (tableY.Starts[y] + t) * intermediateStride + x * 4;
                    a0 += (long)w * intermediate[p];
                    a1 += (long)w * intermediate[p + 1];
                    a2 += (long)w * intermediate[p + 2];
                    a3 += (long)w * intermediate[p + 3];
                }

                var q = (y * destinationWidth + x) * 4;
                destination[q] = Clamp(a0);
                destination[q + 1] = Clamp(a1);
                destination[q + 2] = Clamp(a2);
                destination[q + 3] = Clamp(a3);
            }
        }

        return destination;
    }

    private static byte Clamp(long value)
    {
        var rounded = (value + 32768) >> 16;
        return rounded <= 0 ? (byte)0 : rounded >= 255 ? (byte)255 : (byte)rounded;
    }

    private sealed class Table
    {
        public int[] Starts = [];
        public int[] Counts = [];
        public int[] Offsets = [];
        public int[] Weights = [];
    }

    /// <summary>与 Resampler.WeightTable.Build 同参数复现（Q16 归一化 + 末项补足）。</summary>
    private static Table BuildTable(int sourceSize, int destinationSize, ImgCs.Imaging.ResamplerKind kind)
    {
        var starts = new int[destinationSize];
        var counts = new int[destinationSize];
        var offsets = new int[destinationSize];
        var weights = new List<int>(destinationSize * 4);

        var scale = (double)sourceSize / destinationSize;
        var filterScale = Math.Max(1.0, scale);
        var radius = kind switch
        {
            ImgCs.Imaging.ResamplerKind.Bilinear => 1.0,
            ImgCs.Imaging.ResamplerKind.Bicubic => 2.0,
            ImgCs.Imaging.ResamplerKind.Lanczos2 => 2.0,
            _ => 3.0,
        };
        var support = radius * filterScale;

        for (var i = 0; i < destinationSize; i++)
        {
            var center = (i + 0.5) * scale;
            var start = (int)Math.Ceiling(center - support - 0.5);
            var end = (int)Math.Floor(center + support - 0.5);
            start = Math.Max(0, start);
            end = Math.Min(sourceSize - 1, end);
            if (end < start)
            {
                var nearest = Math.Clamp((int)center, 0, sourceSize - 1);
                start = nearest;
                end = nearest;
            }

            var count = end - start + 1;
            var raw = new double[count];
            double sum = 0;
            for (var t = 0; t < count; t++)
            {
                var distance = (start + t + 0.5 - center) / filterScale;
                var weight = Kernel(kind, distance);
                raw[t] = weight;
                sum += weight;
            }

            if (sum <= 0)
            {
                raw[0] = 1;
                sum = 1;
            }

            starts[i] = start;
            counts[i] = count;
            offsets[i] = weights.Count;
            var accumulated = 0;
            for (var t = 0; t < count; t++)
            {
                var quantized = (int)Math.Round(raw[t] / sum * 65536);
                accumulated += quantized;
                weights.Add(quantized);
            }

            weights[weights.Count - 1] += 65536 - accumulated;
        }

        return new Table { Starts = starts, Counts = counts, Offsets = offsets, Weights = weights.ToArray() };
    }

    private static double Kernel(ImgCs.Imaging.ResamplerKind kind, double x)
    {
        var absolute = Math.Abs(x);
        switch (kind)
        {
            case ImgCs.Imaging.ResamplerKind.Bilinear:
                return absolute < 1.0 ? 1.0 - absolute : 0.0;
            case ImgCs.Imaging.ResamplerKind.Bicubic:
                if (absolute <= 1.0) return (1.5 * absolute - 2.5) * absolute * absolute + 1.0;
                if (absolute < 2.0) return ((-0.5 * absolute + 2.5) * absolute - 4.0) * absolute + 2.0;
                return 0.0;
            case ImgCs.Imaging.ResamplerKind.Lanczos2:
                if (absolute >= 2.0) return 0.0;
                if (absolute == 0.0) return 1.0;
                var p2 = Math.PI * absolute;
                // 与生产实现共用确定性 SinPi（NFR-06）：本测试锁定的是 SIMD 累加与标量累加的等价性。
                return 2.0 * ImgCs.Imaging.Resampler.SinPi(absolute) * ImgCs.Imaging.Resampler.SinPi(absolute / 2.0) / (p2 * p2);
            default:
                if (absolute >= 3.0) return 0.0;
                if (absolute == 0.0) return 1.0;
                var p3 = Math.PI * absolute;
                return 3.0 * ImgCs.Imaging.Resampler.SinPi(absolute) * ImgCs.Imaging.Resampler.SinPi(absolute / 3.0) / (p3 * p3);
        }
    }

    [Theory]
    [InlineData(ImgCs.Imaging.ResamplerKind.Bilinear)]
    [InlineData(ImgCs.Imaging.ResamplerKind.Bicubic)]
    [InlineData(ImgCs.Imaging.ResamplerKind.Lanczos2)]
    [InlineData(ImgCs.Imaging.ResamplerKind.Lanczos3)]
    public void Simd_MatchesScalar_ForDownscale(ImgCs.Imaging.ResamplerKind kind)
    {
        var sourceWidth = 64;
        var sourceHeight = 48;
        var source = TestCorpus.Build(TestCorpusProfile.Gradient, sourceWidth, sourceHeight, 21);
        var destinationWidth = 23;
        var destinationHeight = 17;

        var actual = new byte[destinationWidth * destinationHeight * 4];
        Assert.True(ImgCs.Imaging.ImageOps.Resize(
            source, sourceWidth, sourceHeight, sourceWidth * 4,
            actual, destinationWidth, destinationHeight, destinationWidth * 4,
            new ImgCs.Imaging.ResizeOptions { Resampler = kind }, out var error), error.ToString());

        var expected = ScalarReference(source, sourceWidth, sourceHeight, sourceWidth * 4, destinationWidth, destinationHeight, kind);
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(ImgCs.Imaging.ResamplerKind.Bilinear)]
    [InlineData(ImgCs.Imaging.ResamplerKind.Lanczos3)]
    public void Simd_MatchesScalar_ForUpscale(ImgCs.Imaging.ResamplerKind kind)
    {
        var sourceWidth = 17;
        var sourceHeight = 13;
        var source = TestCorpus.Build(TestCorpusProfile.PhotoLike, sourceWidth, sourceHeight, 22);
        var destinationWidth = 41;
        var destinationHeight = 37;

        var actual = new byte[destinationWidth * destinationHeight * 4];
        Assert.True(ImgCs.Imaging.ImageOps.Resize(
            source, sourceWidth, sourceHeight, sourceWidth * 4,
            actual, destinationWidth, destinationHeight, destinationWidth * 4,
            new ImgCs.Imaging.ResizeOptions { Resampler = kind }, out var error), error.ToString());

        var expected = ScalarReference(source, sourceWidth, sourceHeight, sourceWidth * 4, destinationWidth, destinationHeight, kind);
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(TestCorpusProfile.WhiteNoise)]
    [InlineData(TestCorpusProfile.Gradient)]
    [InlineData(TestCorpusProfile.UiLowEntropy)]
    [InlineData(TestCorpusProfile.PhotoLike)]
    [InlineData(TestCorpusProfile.TextLike)]
    public void Simd_MatchesScalar_AcrossCorpus(TestCorpusProfile profile)
    {
        var sourceWidth = 40;
        var sourceHeight = 30;
        var source = TestCorpus.Build(profile, sourceWidth, sourceHeight, 23);
        var destinationWidth = 19;
        var destinationHeight = 15;

        var actual = new byte[destinationWidth * destinationHeight * 4];
        Assert.True(ImgCs.Imaging.ImageOps.Resize(
            source, sourceWidth, sourceHeight, sourceWidth * 4,
            actual, destinationWidth, destinationHeight, destinationWidth * 4,
            ImgCs.Imaging.ResizeOptions.Default, out var error), error.ToString());

        var expected = ScalarReference(source, sourceWidth, sourceHeight, sourceWidth * 4, destinationWidth, destinationHeight, ImgCs.Imaging.ResamplerKind.Lanczos3);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void AccumulatorStaysWithinInt32()
    {
        // ADR-018 风险项：int32 累加是否够用。这里不用「65536×255×64」的纯数学上界
        // （恒真断言，表参数变化也不会红），而是用与生产同参数的核权表实测最坏值：
        // 8× 下采样时 Lanczos3 的 tap 数与归一化后的权重逐项取绝对值再乘 255。
        // 若核支撑域、tap 上限或归一化方式改变，这里的实测上界会随之变化并可能转红。
        const int sourceSize = 640;
        const int destinationSize = 80;
        var table = BuildTable(sourceSize, destinationSize, ImgCs.Imaging.ResamplerKind.Lanczos3);
        long worst = 0;
        var maxTaps = 0;
        for (var i = 0; i < table.Counts.Length; i++)
        {
            maxTaps = Math.Max(maxTaps, table.Counts[i]);
            long sum = 0;
            var offset = table.Offsets[i];
            for (var t = 0; t < table.Counts[i]; t++)
            {
                sum += Math.Abs((long)table.Weights[offset + t]) * 255;
            }

            worst = Math.Max(worst, sum);
        }

        Assert.True(maxTaps > 0, "权重表为空");
        Assert.True(worst < int.MaxValue, $"实际权重表累加上界 {worst}（最多 {maxTaps} tap）超出 int32");
    }
}
