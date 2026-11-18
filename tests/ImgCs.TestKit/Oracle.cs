// 对拍 oracle（requirements 5.1-1）：无损路径逐字节，有损路径按 PSNR 与最大绝对误差。
// 只用于测试侧，不进 src/（ADR-005 要求浮点参考只在测试侧）。
using System.Security.Cryptography;

namespace ImgCs.TestKit;

/// <summary>有损比较的汇总结果。差异像素占比只作诊断，不作判据（requirements 2.4）。</summary>
public readonly struct DifferenceSummary
{
    public DifferenceSummary(int maxAbsoluteError, double meanSquaredError, double differingPixelRatio, bool lengthsMatch)
    {
        MaxAbsoluteError = maxAbsoluteError;
        MeanSquaredError = meanSquaredError;
        DifferingPixelRatio = differingPixelRatio;
        LengthsMatch = lengthsMatch;
    }

    /// <summary>逐分量最大绝对误差（0 至 255）。</summary>
    public int MaxAbsoluteError { get; }

    /// <summary>逐分量均方误差（按全部样本计）。</summary>
    public double MeanSquaredError { get; }

    /// <summary>存在差异的像素数占比较（按 4 字节一个像素计）。</summary>
    public double DifferingPixelRatio { get; }

    /// <summary>两段数据的长度是否相同；长度不同时只比较公共部分。</summary>
    public bool LengthsMatch { get; }

    /// <summary>PSNR（dB）。两段完全相同时为 <see cref="double.PositiveInfinity"/>。</summary>
    public double Psnr => MeanSquaredError == 0 ? double.PositiveInfinity : 10 * Math.Log10(255.0 * 255.0 / MeanSquaredError);
}

/// <summary>对拍判定阈值（requirements 2.4）。</summary>
public static class OracleThresholds
{
    /// <summary>有损格式 PSNR 下限（dB）。</summary>
    public const double MinPsnrDb = 38.0;

    /// <summary>有损格式最大绝对误差上限（LSB）。</summary>
    public const int MaxAbsoluteErrorLsb = 3;

    /// <summary>差异像素占比超过该值时须给解释（只作诊断）。</summary>
    public const double ExplainRatio = 0.05;
}

/// <summary>逐字节与有损两条对拍路径。</summary>
public static class Oracle
{
    /// <summary>无损判定：长度相同且每个字节相同。</summary>
    public static bool BytesEqual(ReadOnlySpan<byte> expected, ReadOnlySpan<byte> actual) =>
        expected.SequenceEqual(actual);

    /// <summary>首个差异位置：相同返回 -1，长度不同返回公共长度。</summary>
    public static int FirstDifference(ReadOnlySpan<byte> expected, ReadOnlySpan<byte> actual)
    {
        var common = Math.Min(expected.Length, actual.Length);
        for (var i = 0; i < common; i++)
        {
            if (expected[i] != actual[i]) return i;
        }
        return expected.Length == actual.Length ? -1 : common;
    }

    /// <summary>SHA-256 十六进制串，用于产物指纹。</summary>
    public static string Sha256Hex(ReadOnlySpan<byte> data) =>
        Convert.ToHexString(SHA256.HashData(data));

    /// <summary>
    /// 有损比较：最大绝对误差、均方误差、差异像素占比。
    /// 按全部样本计算 MSE（RGBA 四通道同权）；差异像素按 4 字节一组判定。
    /// </summary>
    public static DifferenceSummary Compare(ReadOnlySpan<byte> expected, ReadOnlySpan<byte> actual)
    {
        var common = Math.Min(expected.Length, actual.Length);
        var lengthsMatch = expected.Length == actual.Length;
        if (common == 0)
        {
            return new DifferenceSummary(0, 0, 0, lengthsMatch);
        }

        long sumSquares = 0;
        var maxError = 0;
        for (var i = 0; i < common; i++)
        {
            var diff = expected[i] - actual[i];
            var absolute = Math.Abs(diff);
            if (absolute > maxError) maxError = absolute;
            sumSquares += (long)diff * diff;
        }

        var pixels = common / 4;
        var differingPixels = 0;
        for (var p = 0; p < pixels; p++)
        {
            var offset = p * 4;
            if (expected[offset] != actual[offset] ||
                expected[offset + 1] != actual[offset + 1] ||
                expected[offset + 2] != actual[offset + 2] ||
                expected[offset + 3] != actual[offset + 3])
            {
                differingPixels++;
            }
        }

        var meanSquaredError = (double)sumSquares / common;
        var ratio = pixels == 0 ? 0 : (double)differingPixels / pixels;
        return new DifferenceSummary(maxError, meanSquaredError, ratio, lengthsMatch);
    }

    /// <summary>
    /// 有损判定：PSNR ≥ 38 dB 且最大绝对误差 ≤ 3 LSB，且长度相同。
    /// </summary>
    public static bool MeetsLossyCriteria(in DifferenceSummary summary) =>
        summary.LengthsMatch &&
        summary.Psnr >= OracleThresholds.MinPsnrDb &&
        summary.MaxAbsoluteError <= OracleThresholds.MaxAbsoluteErrorLsb;
}
