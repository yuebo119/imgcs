// 块内 RD 动态规划（简化 trellis）：状态为 token 上下文与前一系数是否为零，
// 逐位置选量化电平，终点计入 EOB，回溯出最小 SSD/4 + lambda*rate 的路径。
// 正向 DCT 的二维 DC 增益为 8，像素域 SSE = 系数域平方误差和 / 4（M·Mᵀ = 4I 推导）。
using System.Runtime.CompilerServices;

namespace ImgCs.Codecs.Webp.Vp8;

internal static partial class Vp8Encoder
{
    // 系数级 RD 的 lambda 相对模式决策 lambda 的比例。模式决策的 lambda 以像素域 SSD 为量纲，
    // 这里用 SSD/4 的系数域失真，同时 rate 以 Q8 位计，实测 8% 在体积与 PSNR 间最稳。
    private const int RdLambdaPercent = 10;

    // 高密度块（非零系数多）的 ±1 调整对体积影响很小，跳过 DP 直接取基电平。
    // WhiteNoise 这类块在 DP 上占约 45% 时间，体积比却已在 1.01–1.04。
    private const int DenseBlockThreshold = 13;

    // 状态：0/1/2 = 上下文 0/1/2 且前一系数非零；3 = 前一系数为零（tokenContext=0）。
    private const int RdStateCount = 4;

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

        // 先取每个位置的基电平，并确定最后一个可能非零的位置。尾部全零位置没有候选，
        // DP 到那里只会重复「零 token + EOB」，截断后产物不变、时间随尾部零长度下降。
        Span<int> baseLevels = stackalloc int[16];
        var lastPosition = firstCoefficient - 1;
        var hasChoice = false;
        var nonzeroCount = 0;
        for (var position = firstCoefficient; position < 16; position++)
        {
            var step = position == 0 ? stepDc : stepAc;
            var baseLevel = Quantize(original[Scan[position]], step);
            baseLevels[position] = baseLevel;
            if (baseLevel != 0)
            {
                lastPosition = position;
                nonzeroCount++;
                if (Math.Abs(baseLevel) <= 3)
                {
                    hasChoice = true;
                }
            }
        }

        if (lastPosition < firstCoefficient)
        {
            for (var position = firstCoefficient; position < 16; position++)
            {
                block[Scan[position]] = 0;
            }

            return;
        }

        // 没有 ±1 候选，或块本身已足够密集时，DP 只有很小收益，直接写回基电平。
        if (!hasChoice || nonzeroCount >= DenseBlockThreshold)
        {
            for (var position = firstCoefficient; position < 16; position++)
            {
                block[Scan[position]] = baseLevels[position];
            }

            return;
        }

        Span<long> suffix = stackalloc long[17];
        for (var position = 15; position >= firstCoefficient; position--)
        {
            var value = original[Scan[position]];
            suffix[position] = suffix[position + 1] + (((long)value * value) / 4);
        }

        var initialState = context == 0 ? 0 : context;
        Span<long> cost = stackalloc long[17 * RdStateCount];
        cost.Fill(long.MaxValue);
        Span<byte> previousState = stackalloc byte[17 * RdStateCount];
        Span<int> chosenLevel = stackalloc int[17 * RdStateCount];
        cost[(firstCoefficient * RdStateCount) + initialState] = 0;

        // 全零块也要写一个 EOB token，作为基准候选。
        var bestCost = suffix[firstCoefficient]
            + ((lambda * EobRateBits(CoefficientRow(plane, firstCoefficient, context))) >> 8);
        var bestPosition = -1;
        var bestState = 0;

        Span<int> candidates = stackalloc int[3];
        Span<int> tokens = stackalloc int[3];
        Span<int> extraBits = stackalloc int[3];
        Span<long> distortions = stackalloc long[3];
        Span<byte> nextStates = stackalloc byte[3];
        Span<bool> magnitudeOne = stackalloc bool[3];
        for (var position = firstCoefficient; position <= lastPosition; position++)
        {
            var value = original[Scan[position]];
            var step = position == 0 ? stepDc : stepAc;
            var baseLevel = baseLevels[position];
            var candidateCount = 0;
            if (baseLevel == 0)
            {
                candidates[candidateCount++] = 0;
            }
            else if (Math.Abs(baseLevel) <= 3)
            {
                candidates[candidateCount++] = baseLevel - 1;
                candidates[candidateCount++] = baseLevel;
                candidates[candidateCount++] = baseLevel + 1;
            }
            else
            {
                candidates[candidateCount++] = baseLevel;
            }

            for (var i = 0; i < candidateCount; i++)
            {
                var level = candidates[i];
                var magnitude = Math.Abs(level);
                tokens[i] = TokenFor(level);
                extraBits[i] = tokens[i] == 0
                    ? 0
                    : (Vp8RateModel.MagnitudeBits[tokens[i]] + 1) * Vp8RateModel.Scale;
                nextStates[i] = level == 0 ? (byte)3 : (magnitude == 1 ? (byte)1 : (byte)2);
                magnitudeOne[i] = magnitude == 1;
                var residual = value - (level * step);
                distortions[i] = ((long)residual * residual) / 4;
            }

            var row0 = CoefficientRow(plane, position, 0);
            var row1 = CoefficientRow(plane, position, 1);
            var row2 = CoefficientRow(plane, position, 2);
            var eobRate1 = position < 15 ? EobRateBits(CoefficientRow(plane, position + 1, 1)) : 0;
            var eobRate2 = position < 15 ? EobRateBits(CoefficientRow(plane, position + 1, 2)) : 0;

            for (var state = 0; state < RdStateCount; state++)
            {
                var current = cost[(position * RdStateCount) + state];
                if (current == long.MaxValue)
                {
                    continue;
                }

                var row = state == 1 ? row1 : state == 2 ? row2 : row0;
                var previousWasZero = state == 3;
                for (var i = 0; i < candidateCount; i++)
                {
                    var rate = previousWasZero
                        ? (int)Vp8RateModel.TokenCostSkipEob[(row * 12) + tokens[i]]
                        : (int)Vp8RateModel.TokenCost[(row * 12) + tokens[i]];
                    var next = current + distortions[i] + ((lambda * (rate + extraBits[i])) >> 8);
                    var nextState = nextStates[i];
                    var index = ((position + 1) * RdStateCount) + nextState;
                    if (next < cost[index])
                    {
                        cost[index] = next;
                        previousState[index] = (byte)state;
                        chosenLevel[index] = candidates[i];
                    }

                    if (candidates[i] == 0)
                    {
                        continue;
                    }

                    // 以当前位置为最后一个非零系数：尾部全零的失真加上 EOB token 的位成本。
                    var terminal = next + suffix[position + 1];
                    if (position < 15)
                    {
                        terminal += (lambda * (magnitudeOne[i] ? eobRate1 : eobRate2)) >> 8;
                    }

                    if (terminal < bestCost)
                    {
                        bestCost = terminal;
                        bestPosition = position;
                        bestState = nextState;
                    }
                }
            }
        }

        if (bestPosition < 0)
        {
            for (var position = firstCoefficient; position < 16; position++)
            {
                block[Scan[position]] = 0;
            }

            return;
        }

        var writePosition = bestPosition;
        var writeState = bestState;
        while (writePosition >= firstCoefficient)
        {
            var index = ((writePosition + 1) * RdStateCount) + writeState;
            block[Scan[writePosition]] = chosenLevel[index];
            writeState = previousState[index];
            writePosition--;
        }

        for (var position = bestPosition + 1; position < 16; position++)
        {
            block[Scan[position]] = 0;
        }
    }

    /// <summary>EOB token 的位成本（Q8）；终止路径的前一系数非零，用普通树。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int EobRateBits(int row) => (int)Vp8RateModel.TokenCost[(row * 12) + 11];
}
