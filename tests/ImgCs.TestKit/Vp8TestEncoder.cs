// 测试侧最小 VP8 关键帧编码器（RFC 6386 第 7 节布尔编码、第 9 至 13 节语法）。
// 目的：造出系数已知的小流，用独立解码器与手算期望作为解码器判据。只做 16x16 单宏块、
// DC_PRED 亮度与色度、不启用分段与环路滤波。
using ImgCs.Codecs.Webp.Vp8;

namespace ImgCs.TestKit;

public sealed class Vp8BoolEncoder
{
    private readonly List<byte> _output = [];
    private uint _range = 255;
    private uint _bottom;
    private int _bitCount = 24;

    public int BoolCount { get; private set; }

    public List<(int Prob, int Bit)> History { get; } = [];

    public void Write(int probability, int bit)
    {
        BoolCount++;
        History.Add((probability, bit));
        var split = 1 + (((_range - 1) * (uint)probability) >> 8);
        if (bit != 0)
        {
            _bottom += split;
            _range -= split;
        }
        else
        {
            _range = split;
        }

        while (_range < 128)
        {
            _range <<= 1;
            if ((_bottom & (1u << 31)) != 0) AddOneToOutput();
            _bottom <<= 1;
            if (--_bitCount == 0)
            {
                _output.Add((byte)(_bottom >> 24));
                _bottom &= (1u << 24) - 1;
                _bitCount = 8;
            }
        }
    }

    public void WriteLiteral(int bits, int value)
    {
        for (var i = bits - 1; i >= 0; i--) Write(128, (value >> i) & 1);
    }

    private void AddOneToOutput()
    {
        for (var i = _output.Count - 1; i >= 0; i--)
        {
            if (_output[i] != 255)
            {
                _output[i]++;
                return;
            }

            _output[i] = 0;
        }
    }

    public byte[] Flush()
    {
        var c = _bitCount;
        var v = _bottom;
        if ((v & (1u << (32 - c))) != 0) AddOneToOutput();
        v <<= c & 7;
        c >>= 3;
        while (--c >= 0) v <<= 8;
        c = 4;
        while (--c >= 0)
        {
            _output.Add((byte)(v >> 24));
            v <<= 8;
        }

        return _output.ToArray();
    }
}

public static class Vp8TestEncoder
{
    public const int Quantizer = 20;

    private static readonly sbyte[] BModeTree = [0, 2, -1, 4, -2, 6, 8, 12, -3, 10, -5, -6, -4, 14, -7, 16, -8, -9];

    private static readonly int[] TreeCoeff = [-11, 2, 0, 4, -1, 6, 8, 12, -2, 10, -3, -4, 14, 16, -5, -6, 18, 20, -7, -8, -9, -10];
    private static readonly byte[] Bands = [0, 1, 2, 3, 6, 4, 5, 6, 6, 6, 6, 6, 6, 6, 6, 7];
    private static readonly byte[] Scan = [0, 1, 4, 8, 5, 2, 3, 6, 9, 12, 13, 10, 7, 11, 14, 15];
    private static readonly byte[][] Categories =
    [
        [159],
        [165, 145],
        [173, 148, 140],
        [176, 155, 140, 135],
        [180, 157, 141, 134, 130],
        [254, 254, 243, 230, 196, 177, 153, 140, 133, 130, 129],
    ];

    /// <summary>编码 16×16 单宏块关键帧；各块系数为自然顺序的 16 个整数。</summary>
    public static byte[] Encode(int[] y2, int[][] y, int[][] u, int[][] v, int subMode = -1, int quantizer = Quantizer)
    {
        var header = new Vp8BoolEncoder();
        WriteHeaderFields(header, subMode, quantizer);
        var headerBytes = header.Flush();

        var tokens = new Vp8BoolEncoder();
        var leftY = new int[4];
        var aboveY = new int[4];
        var leftU = new int[2];
        var aboveU = new int[2];
        var leftV = new int[2];
        var aboveV = new int[2];

        var hasY2 = subMode < 0;
        if (hasY2)
        {
            var y2NonZero = WriteCoefficients(tokens, plane: 1, firstCoefficient: 0, context: 0, y2);
            _ = y2NonZero;
        }

        for (var by = 0; by < 4; by++)
        for (var bx = 0; bx < 4; bx++)
        {
            var context = leftY[by] + aboveY[bx];
            var nonzero = WriteCoefficients(tokens, plane: hasY2 ? 0 : 3, firstCoefficient: hasY2 ? 1 : 0, context, y[by * 4 + bx]);
            leftY[by] = nonzero;
            aboveY[bx] = nonzero;
        }

        for (var j = 0; j < 4; j++)
        {
            var bx = j & 1;
            var by = j >> 1;
            var nonzero = WriteCoefficients(tokens, plane: 2, firstCoefficient: 0, context: leftU[by] + aboveU[bx], u[j]);
            leftU[by] = nonzero;
            aboveU[bx] = nonzero;
        }

        for (var j = 0; j < 4; j++)
        {
            var bx = j & 1;
            var by = j >> 1;
            var nonzero = WriteCoefficients(tokens, plane: 2, firstCoefficient: 0, context: leftV[by] + aboveV[bx], v[j]);
            leftV[by] = nonzero;
            aboveV[bx] = nonzero;
        }

        var tokenBytes = tokens.Flush();

        var buffer = new byte[10 + headerBytes.Length + tokenBytes.Length];
        var tag = (1 << 4) | (headerBytes.Length << 5); // key frame、show_frame、首分区长度
        buffer[0] = (byte)tag;
        buffer[1] = (byte)(tag >> 8);
        buffer[2] = (byte)(tag >> 16);
        buffer[3] = 0x9D;
        buffer[4] = 0x01;
        buffer[5] = 0x2A;
        buffer[6] = 16; // 宽度（VP8 存实际宽度）
        buffer[7] = 0;
        buffer[8] = 16; // 高度
        buffer[9] = 0;
        headerBytes.CopyTo(buffer, 10);
        tokenBytes.CopyTo(buffer, 10 + headerBytes.Length);
        return buffer;
    }


    /// <summary>只写帧头与宏块头（不含令牌），供布尔序列对账。</summary>
    public static void WriteHeaderFields(Vp8BoolEncoder header, int subMode = -1, int quantizer = Quantizer)
    {
        header.Write(128, 0); // color_space
        header.Write(128, 0); // clamping_type
        header.Write(128, 0); // segmentation_enabled
        header.Write(128, 0); // filter_type（简单滤波）
        header.WriteLiteral(6, 0); // loop_filter_level
        header.WriteLiteral(3, 0); // sharpness
        header.Write(128, 0); // loop_filter_adj_enable
        header.WriteLiteral(2, 0); // 1 个令牌分区
        header.WriteLiteral(7, quantizer);
        for (var i = 0; i < 5; i++) header.Write(128, 0); // 量化增量缺省
        header.Write(128, 1); // refresh_entropy_probs
        for (var i = 0; i < 4; i++)
        for (var j = 0; j < 8; j++)
        for (var k = 0; k < 3; k++)
        for (var l = 0; l < 11; l++)
        {
            var index = ((i * 8 + j) * 3 + k) * 11 + l;
            header.Write(Vp8Tables.CoeffUpdateProbs[index], 0);
        }

        header.Write(128, 0); // mb_no_skip_coeff

        // 宏块头：kf_ymode_tree 的 DC_PRED 路径 = 1,0,0，B_PRED = 0；uv_mode_tree 的 DC_PRED = 0
        if (subMode < 0)
        {
            header.Write(Vp8Tables.KfYModeProb[0], 1);
            header.Write(Vp8Tables.KfYModeProb[1], 0);
            header.Write(Vp8Tables.KfYModeProb[2], 0);
        }
        else
        {
            header.Write(Vp8Tables.KfYModeProb[0], 0);
            for (var i = 0; i < 16; i++)
            {
                var above = i >= 4 ? subMode : 0;
                var left = i % 4 > 0 ? subMode : 0;
                var band = (above * 10 + left) * 9;
                var probabilities = Vp8Tables.KfBModeProb.AsSpan(band, 9);
                WriteTreeSymbol(header, BModeTree, probabilities, subMode);
            }
        }

        header.Write(Vp8Tables.KfUvModeProb[0], 0);

    }

    private static int WriteCoefficients(Vp8BoolEncoder encoder, int plane, int firstCoefficient, int context, int[] natural)
    {
        var hasCoefficients = false;
        var start = (plane * 8) * 3 * 11 + context * 11;
        var previousWasZero = false;
        for (var position = firstCoefficient; position < 16; position++)
        {
            var value = natural[Scan[position]];
            var anyLeft = false;
            for (var later = position; later < 16; later++)
            {
                if (natural[Scan[later]] != 0)
                {
                    anyLeft = true;
                    break;
                }
            }

            var band = Bands[position];
            var probabilities = Vp8Tables.DefaultCoeffProbs.AsSpan(start + band * 33, 11);
            if (!anyLeft)
            {
                WriteSymbol(encoder, probabilities, 11, skipRoot: false);
                return hasCoefficients ? 1 : 0;
            }

            if (value != 0) hasCoefficients = true;

            var (token, extraBits, extraValue) = TokenFor(value);
            WriteSymbol(encoder, probabilities, token, skipRoot: previousWasZero);
            if (extraBits > 0) WriteExtra(encoder, extraValue, extraBits);
            if (value != 0) encoder.Write(128, value < 0 ? 1 : 0);
            context = Math.Min(Math.Abs(value), 2);
            start = (plane * 8) * 3 * 11 + context * 11;
            previousWasZero = value == 0;
        }

        return hasCoefficients ? 1 : 0;
    }

    private static (int Token, int ExtraBits, int ExtraValue) TokenFor(int value)
    {
        var magnitude = Math.Abs(value);
        if (magnitude == 0) return (0, 0, 0);
        if (magnitude <= 4) return (magnitude, 0, 0);
        if (magnitude <= 6) return (5, 1, magnitude - 5);
        if (magnitude <= 10) return (6, 2, magnitude - 7);
        if (magnitude <= 18) return (7, 3, magnitude - 11);
        if (magnitude <= 34) return (8, 4, magnitude - 19);
        if (magnitude <= 66) return (9, 5, magnitude - 35);
        return (10, 11, magnitude - 67);
    }

    private static void WriteExtra(Vp8BoolEncoder encoder, int value, int bits)
    {
        var probabilities = Categories[bits switch { 1 => 0, 2 => 1, 3 => 2, 4 => 3, 5 => 4, _ => 5 }];
        for (var i = 0; i < bits; i++)
        {
            var bit = (value >> (bits - 1 - i)) & 1;
            encoder.Write(probabilities[i], bit);
        }
    }

    private static void WriteSymbol(Vp8BoolEncoder encoder, ReadOnlySpan<byte> probabilities, int symbol, bool skipRoot)
    {
        // 前一个记号是 DCT_0 时，编码端与解码端都不写/不读 EOB 分支，直接从节点 2 开始
        var node = skipRoot ? 2 : 0;
        while (true)
        {
            for (var branch = 0; branch < 2; branch++)
            {
                var next = TreeCoeff[node + branch];
                if (next <= 0)
                {
                    if (-next == symbol)
                    {
                        encoder.Write(probabilities[node >> 1], branch);
                        return;
                    }
                }
                else if (SubtreeContains(next, symbol))
                {
                    encoder.Write(probabilities[node >> 1], branch);
                    node = next;
                    goto nextNode;
                }
            }

            throw new InvalidOperationException($"token {symbol} not found in tree");

            nextNode: ;
        }
    }

    private static void WriteTreeSymbol(Vp8BoolEncoder encoder, ReadOnlySpan<sbyte> tree, ReadOnlySpan<byte> probabilities, int symbol)
    {
        var node = 0;
        while (true)
        {
            for (var branch = 0; branch < 2; branch++)
            {
                var next = tree[node + branch];
                if (next <= 0)
                {
                    if (-next == symbol)
                    {
                        encoder.Write(probabilities[node >> 1], branch);
                        return;
                    }
                }
                else if (SubtreeContainsSbyte(tree, next, symbol))
                {
                    encoder.Write(probabilities[node >> 1], branch);
                    node = next;
                    goto nextNode;
                }
            }

            throw new InvalidOperationException($"symbol {symbol} not found");

            nextNode: ;
        }
    }

    private static bool SubtreeContainsSbyte(ReadOnlySpan<sbyte> tree, int node, int symbol)
    {
        for (var branch = 0; branch < 2; branch++)
        {
            var next = tree[node + branch];
            if (next <= 0)
            {
                if (-next == symbol) return true;
            }
            else if (SubtreeContainsSbyte(tree, next, symbol))
            {
                return true;
            }
        }

        return false;
    }

    private static bool SubtreeContains(int node, int symbol)
    {
        for (var branch = 0; branch < 2; branch++)
        {
            var next = TreeCoeff[node + branch];
            if (next <= 0)
            {
                if (-next == symbol) return true;
            }
            else if (SubtreeContains(next, symbol))
            {
                return true;
            }
        }

        return false;
    }
}
