// VP8 编码的系数 token 写出分片：EOB 判定、token 分类、幅度位与概率树写位。
namespace ImgCs.Codecs.Webp.Vp8;

internal static partial class Vp8Encoder
{
    /// <summary>
    /// 写出（或只统计）一个系数块的 token。<paramref name="tokens"/> 为 null 时只累计概率统计，
    /// 供「分析一遍 + 令牌回放」的第一遍使用。
    /// </summary>
    private static void WriteBlock(
        Vp8RangeEncoder? tokens,
        int plane,
        int firstCoefficient,
        int context,
        ReadOnlySpan<int> block,
        bool hasNonZero,
        byte[] coeffProbs,
        Vp8TokenStats? stats)
    {
        if (!hasNonZero)
        {
            // 全零块：单个 EOB token，位置取首系数、沿用宏块上下文、EOB 分支可达。
            WriteTokenAt(tokens, plane, firstCoefficient, context, skipEob: false, 11, coeffProbs, stats);
            return;
        }

        var last = -1;
        for (var position = 15; position >= firstCoefficient; position--)
        {
            if (block[Scan[position]] != 0)
            {
                last = position;
                break;
            }
        }

        var previousWasZero = false;
        var tokenContext = context;
        for (var position = firstCoefficient; position <= last; position++)
        {
            var value = block[Scan[position]];
            var token = TokenFor(value);
            WriteTokenAt(tokens, plane, position, tokenContext, previousWasZero, token, coeffProbs, stats);
            if (token != 0)
            {
                WriteMagnitude(tokens, token, Math.Abs(value));
                tokens?.WriteBit(128, value < 0 ? 1 : 0);
            }

            tokenContext = Math.Min(Math.Abs(value), 2);
            previousWasZero = value == 0;
        }

        // last 之后还有系数位时补 EOB；last==15 时循环已覆盖全部位置，无需 EOB。
        if (last < 15)
        {
            WriteTokenAt(tokens, plane, last + 1, tokenContext, previousWasZero, 11, coeffProbs, stats);
        }
    }

    private static int TokenFor(int value)
    {
        var magnitude = Math.Abs(value);
        return magnitude switch
        {
            0 => 0,
            1 => 1,
            2 => 2,
            3 => 3,
            4 => 4,
            <= 6 => 5,
            <= 10 => 6,
            <= 18 => 7,
            <= 34 => 8,
            <= 66 => 9,
            _ => 10,
        };
    }

    private static void WriteMagnitude(Vp8RangeEncoder? tokens, int token, int magnitude)
    {
        if (tokens is null) return;
        switch (token)
        {
            case 5:
                tokens.WriteBit(Vp8Tables.Pcat1[0], (magnitude - 5) & 1);
                break;
            case 6:
                WriteExtra(tokens, Vp8Tables.Pcat2, magnitude - 7);
                break;
            case 7:
                WriteExtra(tokens, Vp8Tables.Pcat3, magnitude - 11);
                break;
            case 8:
                WriteExtra(tokens, Vp8Tables.Pcat4, magnitude - 19);
                break;
            case 9:
                WriteExtra(tokens, Vp8Tables.Pcat5, magnitude - 35);
                break;
            case 10:
                WriteExtra(tokens, Vp8Tables.Pcat6, magnitude - 67);
                break;
        }
    }

    /// <summary>
    /// 与解码器 ReadExtra 对偶：解码器从左到右累积 `value = value*2 + bit`，
    /// 故编码器先写最高位、使用 <c>probabilities[0]</c>。
    /// </summary>
    private static void WriteExtra(Vp8RangeEncoder tokens, ReadOnlySpan<byte> probabilities, int value)
    {
        var count = probabilities.Length;
        for (var i = 0; i < count; i++)
        {
            tokens.WriteBit(probabilities[i], (value >> (count - 1 - i)) & 1);
        }
    }

    /// <summary>
    /// 按 (plane, 位置→band, context) 定位概率行并写 token；
    /// <paramref name="skipEob"/> 为真时从树索引 2 起（前系数为零，EOB 分支不可达）。
    /// </summary>
    private static void WriteTokenAt(
        Vp8RangeEncoder? tokens,
        int plane,
        int position,
        int context,
        bool skipEob,
        int token,
        byte[] coeffProbs,
        Vp8TokenStats? stats)
    {
        var band = Vp8Tables.CoeffBands[Math.Clamp(position, 0, 15)];
        var row = Vp8Tables.CoeffProbabilityIndex(plane, band, context);
        var probabilities = coeffProbs.AsSpan(row, 11);
        // 预计算路径：统计与写位共享同一份 (节点, 分支) 序列，不再递归判定子树。
        var path = (skipEob ? 12 : 0) + token;
        var depth = Vp8Tables.TokenPathDepths[path];
        for (var i = 0; i < depth; i++)
        {
            var entry = (path * Vp8Tables.TokenPathStride) + i;
            var node = Vp8Tables.TokenPathNodes[entry];
            var bit = Vp8Tables.TokenPathBits[entry];
            stats?.Count(row + node, bit);
            tokens?.WriteBit(probabilities[node], bit);
        }
    }
}
