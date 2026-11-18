// 逐字节对拍与哨兵机制。对拍回答「产物有没有变」，哨兵回答「这一批测量可不可信」。
using System.Security.Cryptography;

namespace ImgCs.Benchmarks;

public static class OracleKit
{
    /// <summary>哈希必须带算法名写进报告，跨算法比较会产出假差异。</summary>
    public static string Sha256Hex(ReadOnlySpan<byte> data) =>
        Convert.ToHexString(SHA256.HashData(data));

    /// <summary>逐字节对照，比哈希更早暴露首个差异位置。</summary>
    public static int FirstDifference(ReadOnlySpan<byte> expected, ReadOnlySpan<byte> actual)
    {
        var common = Math.Min(expected.Length, actual.Length);
        for (var i = 0; i < common; i++)
        {
            if (expected[i] != actual[i]) return i;
        }
        return expected.Length == actual.Length ? -1 : common;
    }
}

/// <summary>一次测量样本。哨兵项选未改动的基准键。</summary>
public sealed record PerfSample(string CaseName, double MedianMs, string ProductHash);

public static class Sentinel
{
    /// <summary>
    /// 哨兵判定。任一条不满足即判整批无效：
    /// 1. 哨兵项漂移不超过容差（默认 2%，ADR-004 决策 3 与 D-01）；
    /// 2. 哨兵项产物哈希与基线一致；
    /// 3. 哨兵项不得缺失。
    /// </summary>
    public static IReadOnlyList<string> Validate(
        IReadOnlyList<PerfSample> baseline,
        IReadOnlyList<PerfSample> current,
        double tolerance = 0.02)
    {
        var problems = new List<string>();
        foreach (var expected in baseline)
        {
            var actual = current.FirstOrDefault(s => s.CaseName == expected.CaseName);
            if (actual is null)
            {
                problems.Add($"哨兵项缺失：{expected.CaseName}");
                continue;
            }

            if (!string.Equals(actual.ProductHash, expected.ProductHash, StringComparison.Ordinal))
            {
                problems.Add($"哨兵项产物变更：{expected.CaseName}（{expected.ProductHash} → {actual.ProductHash}）");
            }

            if (expected.MedianMs > 0)
            {
                var drift = Math.Abs(actual.MedianMs - expected.MedianMs) / expected.MedianMs;
                if (drift > tolerance)
                {
                    problems.Add($"哨兵项漂移 {drift:P1} 超容差 {tolerance:P0}：{expected.CaseName}");
                }
            }
        }

        return problems;
    }
}
