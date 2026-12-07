// VP8 系数概率统计与更新（RFC 6386 §13.4）：关键帧头可就地更新 4×8×3×11 个系数概率，
// 更新后的表用于本帧的 token 分区。两遍编码：第一遍按默认表统计树的 0/1 分支计数，第二遍用更新表写出。
namespace ImgCs.Codecs.Webp.Vp8;

internal sealed class Vp8TokenStats
{
    public const int ProbabilityCount = 4 * 8 * 3 * 11;

    private readonly int[] _zero = new int[ProbabilityCount];
    private readonly int[] _one = new int[ProbabilityCount];

    /// <summary>记录一次树分支的 0/1 计数；<paramref name="index"/> 是概率表下标（行×11+节点）。</summary>
    public void Count(int index, int bit)
    {
        if (bit == 0) _zero[index]++;
        else _one[index]++;
    }

    /// <summary>
    /// 由计数推导新的系数概率表。样本数不足或改动幅度过小时保留默认值：
    /// 一次更新要付 1 位标志 + 8 位新概率，微调不划算。概率夹在 1..255（0 与 255 对区间编码器是退化值）。
    /// </summary>
    public void ApplyTo(byte[] probabilities)
    {
        for (var i = 0; i < ProbabilityCount; i++)
        {
            var zero = _zero[i];
            var one = _one[i];
            var total = zero + one;
            if (total < 16) continue;

            var updated = (zero * 256 + (total / 2)) / total;
            if (updated < 1) updated = 1;
            else if (updated > 255) updated = 255;
            if (Math.Abs(updated - Vp8Tables.DefaultCoeffProbs[i]) < 4) continue;
            probabilities[i] = (byte)updated;
        }
    }
}
