using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Oracle")]
public class OracleTests
{
    [Fact]
    public void Lossless_EqualBytes_ReturnsTrue()
    {
        byte[] data = [1, 2, 3, 4, 5];
        Assert.True(Oracle.BytesEqual(data, (byte[])data.Clone()));
    }

    [Fact]
    public void Lossless_SingleByteChange_ReturnsFalse()
    {
        byte[] expected = [1, 2, 3, 4, 5];
        byte[] actual = [1, 2, 9, 4, 5];
        Assert.False(Oracle.BytesEqual(expected, actual));
        Assert.Equal(2, Oracle.FirstDifference(expected, actual));
    }

    [Fact]
    public void Lossless_IdenticalInput_FirstDifferenceIsMinusOne()
    {
        byte[] data = [7, 7, 7];
        Assert.Equal(-1, Oracle.FirstDifference(data, data));
    }

    [Fact]
    public void Lossless_LengthMismatch_FirstDifferenceIsCommonLength()
    {
        byte[] expected = [1, 2, 3, 4];
        byte[] actual = [1, 2, 3];
        Assert.Equal(3, Oracle.FirstDifference(expected, actual));
        Assert.False(Oracle.BytesEqual(expected, actual));
    }

    [Fact]
    public void Lossless_Sha256_MatchesKnownVector()
    {
        var hash = Oracle.Sha256Hex("abc"u8);
        Assert.Equal("BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD", hash);
    }

    [Fact]
    public void Lossy_Psnr_MatchesHandComputedValue()
    {
        // 单像素 4 通道：一个分量差 2，其余相同 → SSE=4，MSE=4/4=1，最大误差 2，
        // PSNR = 10·log10(255²/1) = 48.130803608679102…
        byte[] expected = [0, 0, 0, 0];
        byte[] actual = [2, 0, 0, 0];

        var summary = Oracle.Compare(expected, actual);

        Assert.Equal(2, summary.MaxAbsoluteError);
        Assert.Equal(1.0, summary.MeanSquaredError, 12);
        Assert.Equal(48.130803608679102, summary.Psnr, 1e-9);
        Assert.Equal(1.0, summary.DifferingPixelRatio, 12);
        Assert.True(summary.LengthsMatch);
    }

    [Fact]
    public void Lossy_DifferingPixelRatio_CountsPixelsNotChannels()
    {
        // 4 像素，仅第二个像素的一个通道差 1 → 差异像素占比 1/4。
        byte[] expected = new byte[16];
        byte[] actual = new byte[16];
        actual[4] = 1;

        var summary = Oracle.Compare(expected, actual);

        Assert.Equal(0.25, summary.DifferingPixelRatio, 12);
        Assert.Equal(1, summary.MaxAbsoluteError);
    }

    [Fact]
    public void Lossy_IdenticalInput_GivesInfinitePsnr()
    {
        byte[] data = new byte[64];
        Array.Fill(data, (byte)128);

        var summary = Oracle.Compare(data, data);

        Assert.Equal(double.PositiveInfinity, summary.Psnr);
        Assert.Equal(0, summary.MaxAbsoluteError);
        Assert.Equal(0.0, summary.DifferingPixelRatio);
        Assert.True(Oracle.MeetsLossyCriteria(summary));
    }

    [Fact]
    public void Lossy_AllBlackVersusAllWhite_GivesZeroDb()
    {
        byte[] black = new byte[16];
        byte[] white = new byte[16];
        Array.Fill(white, (byte)255);

        var summary = Oracle.Compare(black, white);

        Assert.Equal(255, summary.MaxAbsoluteError);
        Assert.Equal(65025.0, summary.MeanSquaredError, 9);
        Assert.Equal(0.0, summary.Psnr, 9);
        Assert.False(Oracle.MeetsLossyCriteria(summary));
    }

    [Fact]
    public void Lossy_MaxErrorThree_PassesCriteria()
    {
        // 均匀误差 3：PSNR = 20·log10(255/3) ≈ 38.58 dB，误差上限 3 LSB，应通过。
        byte[] expected = new byte[16];
        byte[] actual = new byte[16];
        Array.Fill(actual, (byte)3);

        var summary = Oracle.Compare(expected, actual);

        Assert.InRange(summary.Psnr, 38.0, 39.0);
        Assert.True(Oracle.MeetsLossyCriteria(summary));
    }

    [Fact]
    public void Lossy_MaxErrorFour_FailsCriteria()
    {
        byte[] expected = new byte[16];
        byte[] actual = new byte[16];
        Array.Fill(actual, (byte)4);

        var summary = Oracle.Compare(expected, actual);

        Assert.InRange(summary.Psnr, 35.0, 37.0);
        Assert.False(Oracle.MeetsLossyCriteria(summary));
    }

    [Fact]
    public void Lossy_LengthMismatch_FailsCriteria()
    {
        byte[] expected = new byte[16];
        byte[] actual = new byte[12];

        var summary = Oracle.Compare(expected, actual);

        Assert.False(summary.LengthsMatch);
        Assert.False(Oracle.MeetsLossyCriteria(summary));
    }

    [Fact]
    public void Lossy_EmptyInputs_AreTreatedAsIdentical()
    {
        var summary = Oracle.Compare([], []);

        Assert.True(summary.LengthsMatch);
        Assert.Equal(0, summary.MaxAbsoluteError);
        Assert.Equal(double.PositiveInfinity, summary.Psnr);
    }
}
