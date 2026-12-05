// VP8 编码的 RD 位成本表：token 树、模式树与幅度位的 -log2(p) 预估。
// 概率全部取 Vp8Tables 的默认表——VP8 的系数概率更新由解码侧在帧末回写，
// 单帧内所有宏块共用同一组默认概率（ADR-026 W1-3 证伪记录），因此每条分支的
// 位成本可在类型初始化时一次算定，运行时只做查表累加。Q8 定点（1 bit = 256）。
namespace ImgCs.Codecs.Webp.Vp8;

internal static class Vp8RateModel
{
    /// <summary>定点刻度：1 bit 记为 256。</summary>
    internal const int Scale = 256;

    private const int CoeffRows = 4 * 8 * 3;

    /// <summary>完整树的 token 成本：<c>((plane*8+band)*3+context)*12 + token</c>。</summary>
    internal static readonly ushort[] TokenCost = new ushort[CoeffRows * 12];

    /// <summary>前系数为零（EOB 分支不可达）时的 token 成本，索引同 <see cref="TokenCost"/>。</summary>
    internal static readonly ushort[] TokenCostSkipEob = new ushort[CoeffRows * 12];

    internal static readonly ushort[] KfYModeCost = new ushort[5];
    internal static readonly ushort[] UvModeCost = new ushort[4];

    /// <summary>B 模式成本：<c>(above*10+left)*10 + mode</c>，上下文共 10×10 组。</summary>
    internal static readonly ushort[] BModeCost = new ushort[100 * 10];

    /// <summary>token 5..10 的幅度位数量（不含符号位；Pcat 各位接近等概，按 1 bit/位计）。</summary>
    internal static readonly byte[] MagnitudeBits = [0, 0, 0, 0, 0, 1, 2, 3, 4, 5, 11];

    static Vp8RateModel()
    {
        for (var row = 0; row < CoeffRows; row++)
        {
            var probabilities = Vp8Tables.DefaultCoeffProbs.AsSpan(row * 11, 11);
            for (var token = 0; token <= 11; token++)
            {
                TokenCost[row * 12 + token] = (ushort)TreeCost(Vp8Tables.CoeffTree, probabilities, 0, token);
                // 跳 EOB 分支时叶 11 不可达，表值无意义但不影响正确性（写入方不会在该状态写 EOB）。
                TokenCostSkipEob[row * 12 + token] = token == 11
                    ? TokenCost[row * 12 + token]
                    : (ushort)TreeCost(Vp8Tables.CoeffTree, probabilities, 2, token);
            }
        }

        for (var mode = 0; mode < 5; mode++)
        {
            KfYModeCost[mode] = (ushort)TreeCost(Vp8Tables.KfYModeTree, Vp8Tables.KfYModeProb, 0, mode);
        }

        for (var mode = 0; mode < 4; mode++)
        {
            UvModeCost[mode] = (ushort)TreeCost(Vp8Tables.UvModeTree, Vp8Tables.KfUvModeProb, 0, mode);
        }

        for (var context = 0; context < 100; context++)
        {
            var probabilities = Vp8Tables.KfBModeProb.AsSpan(context * 9, 9);
            for (var mode = 0; mode < 10; mode++)
            {
                BModeCost[context * 10 + mode] = (ushort)TreeCost(Vp8Tables.BModeTree, probabilities, 0, mode);
            }
        }
    }

    /// <summary>按树路径累加各分支的 -log2(p)；<paramref name="startIndex"/> 非零时跳过 EOB 分支。</summary>
    private static int TreeCost(ReadOnlySpan<sbyte> tree, ReadOnlySpan<byte> probabilities, int startIndex, int value)
    {
        var cost = 0;
        var index = startIndex;
        while (true)
        {
            var left = tree[index];
            var goLeft = Vp8Tables.SubtreeContains(tree, left, value);
            cost += BitCost(probabilities[index >> 1], goLeft ? 0 : 1);
            index = goLeft ? left : tree[index + 1];
            if (index <= 0)
            {
                return cost;
            }
        }
    }

    private static int BitCost(int probability, int bit)
    {
        var scaled = bit == 0 ? probability : 256 - probability;
        if (scaled < 1)
        {
            scaled = 1;
        }

        return (int)Math.Round(-Math.Log2(scaled / 256.0) * Scale);
    }
}
