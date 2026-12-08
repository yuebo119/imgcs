// 系数级 RD 量化（简化 trellis）：对 |level|≤3 的系数试 round±1，再单独评估尾部清零以利用 EOB 提前。
// 正向 DCT 的二维 DC 增益为 8，像素域 SSE = 系数域平方误差和 / 4（M·Mᵀ = 4I 推导）。
using System.Runtime.CompilerServices;

namespace ImgCs.Codecs.Webp.Vp8;

internal static partial class Vp8Encoder
{
    // 系数级 RD 的 lambda 相对模式决策 lambda 的比例。模式决策的 lambda 以像素域 SSD 为量纲，
    // 这里用 SSD/4 的系数域失真，同时 rate 以 Q8 位计，实测 8% 在体积与 PSNR 间最稳。
    private const int RdLambdaPercent = 8;

    /// <summary>
    /// 对一个块的量化系数做 RD 选择。输入原位系数（DCT 域），输出量化电平，写回 <paramref name="block"/>。
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void QuantizeRdBlock(
        Span<int> block,
        int plane,
        int firstCoefficient,
        int context,
        int stepDc,
        int stepAc,
        long lambda)
    {
        lambda = Math.Max(1, lambda * RdLambdaPercent / 100);
        Span<int> original = stackalloc int[16];
        block[..16].CopyTo(original);

        var tokenContext = context;
        var previousWasZero = false;
        for (var position = firstCoefficient; position < 16; position++)
        {
            var index = Scan[position];
            var value = block[index];
            var step = position == 0 ? stepDc : stepAc;
            var baseLevel = Quantize(value, step);

            // 零与大幅值不试邻域：零的选择已是最省位的，|level|>3 的 ±1 调整收益低于评估成本。
            if (baseLevel == 0 || Math.Abs(baseLevel) > 3)
            {
                block[index] = baseLevel;
                tokenContext = Math.Min(Math.Abs(baseLevel), 2);
                previousWasZero = baseLevel == 0;
                continue;
            }

            var row = CoefficientRow(plane, position, Math.Min(tokenContext, 2));
            var bestLevel = baseLevel;
            var bestCost = long.MaxValue;
            for (var delta = -1; delta <= 1; delta++)
            {
                var level = baseLevel + delta;
                var residual = value - (level * step);
                var distortion = ((long)residual * residual) / 4;
                // 位成本是 Q8（256=1 bit）；系数级决策把 lambda 折回「每 bit」量级，
                // 否则 rate 项比单个系数的失真大两个数量级，会把系数全部清零。
                var cost = distortion + ((lambda * TokenRateBits(row, previousWasZero, level)) >> 8);
                if (cost < bestCost)
                {
                    bestCost = cost;
                    bestLevel = level;
                }
            }

            block[index] = bestLevel;
            tokenContext = Math.Min(Math.Abs(bestLevel), 2);
            previousWasZero = bestLevel == 0;
        }

        // 逐系数决策看不见 EOB：清零最后一个非零系数可以让 EOB 提前，省掉尾部零 token 与旧 EOB。
        // 这里用整块重算的位成本补一次尾部评估，只有 last<15（存在 EOB）时生效。
        TrimLastCoefficient(block, original, plane, firstCoefficient, context, lambda);
    }

    /// <summary>评估清零最后一个非零系数是否划算；EOB 提前的位成本由整块重算给出。</summary>
    private static void TrimLastCoefficient(
        Span<int> block,
        ReadOnlySpan<int> original,
        int plane,
        int firstCoefficient,
        int context,
        long lambda)
    {
        var last = 15;
        while (last >= firstCoefficient && block[Scan[last]] == 0)
        {
            last--;
        }

        if (last < firstCoefficient || last >= 15)
        {
            return;
        }

        var level = block[Scan[last]];
        var originalValue = original[Scan[last]];
        var oldBits = EstimateBlockBits(plane, firstCoefficient, context, block, hasNonZero: true);
        block[Scan[last]] = 0;

        var hasNonZero = false;
        for (var position = last - 1; position >= firstCoefficient; position--)
        {
            if (block[Scan[position]] != 0)
            {
                hasNonZero = true;
                break;
            }
        }

        var newBits = EstimateBlockBits(plane, firstCoefficient, context, block, hasNonZero);
        var distortion = ((long)originalValue * originalValue) / 4;
        // 尾部清零影响的是一整块，比单系数决策更敏感；用半个 lambda 提高清零门槛。
        var delta = distortion + (((lambda / 2) * (newBits - oldBits)) >> 8);
        if (delta >= 0)
        {
            block[Scan[last]] = level;
        }
    }

    /// <summary>与 <c>EstimateBlockBits</c> 同口径的单 token 位成本（Q8）。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int TokenRateBits(int row, bool previousWasZero, int level)
    {
        var token = TokenFor(level);
        var cost = previousWasZero
            ? (int)Vp8RateModel.TokenCostSkipEob[(row * 12) + token]
            : (int)Vp8RateModel.TokenCost[(row * 12) + token];
        if (token != 0)
        {
            cost += (Vp8RateModel.MagnitudeBits[token] + 1) * Vp8RateModel.Scale;
        }

        return cost;
    }
}
