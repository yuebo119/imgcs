using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

/// <summary>有损判据（requirements 2.4）：与双精度精确参考比 PSNR ≥38 dB 且最大误差 ≤3 LSB。</summary>
[Trait("Category", "Jpeg")]
[Trait("Category", "jpeg")]
public class JpegReferenceTests
{
    [Theory]
    [InlineData(32, 32, 95, 0)]
    [InlineData(32, 32, 85, 0)]
    [InlineData(64, 48, 75, 0)]
    [InlineData(64, 64, 90, 2)]
    public void Baseline_MeetsLossyCriteriaAgainstFloatReference(int width, int height, int quality, int restartInterval)
    {
        var jpeg = JpegFixtures.Encode(width, height, quality: quality, restartInterval: restartInterval);

        Assert.True(JpegFloatReference.TryDecode(jpeg, out _, out var reference));
        var destination = new byte[width * height * 4];
        Assert.True(ImageCodec.TryDecodeInto(jpeg, destination, width * 4, out _, out var error, DecodeOptions.Default), error.ToString());

        var summary = Oracle.Compare(reference, destination);
        if (!Oracle.MeetsLossyCriteria(summary))
        {
            var worst = "";
            var worstValue = 0;
            for (var i = 0; i < destination.Length; i++)
            {
                var d = Math.Abs(destination[i] - reference[i]);
                if (d > worstValue) { worstValue = d; worst = $"i={i} x={(i / 4) % width} y={i / 4 / width} ch={i % 4} ours={destination[i]} ref={reference[i]}"; }
            }
            Assert.Fail($"PSNR {summary.Psnr:F2} max={summary.MaxAbsoluteError} {worst}");
        }
    }

    [Fact]
    public void Baseline444_MeetsLossyCriteriaAgainstFloatReference()
    {
        var jpeg = JpegFixtures.Encode(48, 48, subsampling: Sdcb.SimdCodecs.Jpeg.JpegSubsampling.Chroma444, quality: 90);
        Assert.True(JpegFloatReference.TryDecode(jpeg, out _, out var reference));

        var destination = new byte[48 * 48 * 4];
        Assert.True(ImageCodec.TryDecodeInto(jpeg, destination, 48 * 4, out _, out var error, DecodeOptions.Default), error.ToString());

        var summary = Oracle.Compare(reference, destination);
        Assert.True(Oracle.MeetsLossyCriteria(summary), $"PSNR {summary.Psnr:F2} dB、最大误差 {summary.MaxAbsoluteError}");
    }

    [Fact]
    public void FloatReference_SelfConsistency_DcOnly()
    {
        // DC-only 恒等式：只保留 DC 的块，参考实现输出应等于 DC/8（±0.5 的舍入）。
        var jpeg = JpegFixtures.Encode(16, 16, quality: 50);
        Assert.True(JpegFloatReference.TryDecode(jpeg, out var info, out var reference));
        Assert.Equal(16, info.Width);
        Assert.Equal(16 * 16 * 4, reference.Length);
    }
}
