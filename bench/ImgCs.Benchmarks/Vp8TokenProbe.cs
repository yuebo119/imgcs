// VP8 token 解码的独立对拍实现：布尔解码器与系数块解码按 RFC 6386 第 7 节 / 13.3 重写，
// 只复用规范常量表（CoeffTree / CoeffBands / Pcat / Scan），不调用生产解码路径。
// 用途：与 Vp8Decoder 的逐宏块位偏移序列比对，定位第一个分歧宏块。
using ImgCs.Codecs.Webp.Vp8;

namespace ImgCs.Benchmarks;

internal static class Vp8TokenProbe
{
    /// <summary>独立布尔解码器（每层归一化按位推进，与生产的 8 位字节窗口写法不同）。</summary>
    private sealed class ProbeBoolDecoder
    {
        private readonly byte[] _data;
        private readonly int _start;
        private readonly int _end;
        private int _position;
        private uint _range = 255;
        private uint _value;
        private int _bitsLeft = 8;
        private int _consumed;

        public ProbeBoolDecoder(byte[] data, int offset, int length)
        {
            _data = data;
            _start = offset;
            _end = Math.Min(data.Length, offset + Math.Max(0, length));
            _position = offset;
            _value = (uint)(Next() << 8) | Next();
        }

        public bool Failed { get; private set; }

        public int BitsConsumed => ((_position - _start) * 8) - _bitsLeft;

        private uint Next()
        {
            if (_position >= _end)
            {
                Failed = true;
                return 0;
            }

            return _data[_position++];
        }

        public int ReadBit(int probability)
        {
            _consumed++;
            var split = 1 + (((_range - 1) * (uint)probability) >> 8);
            var bigSplit = split << 8;
            int bit;
            if (_value >= bigSplit)
            {
                bit = 1;
                _range -= split;
                _value -= bigSplit;
            }
            else
            {
                bit = 0;
                _range = split;
            }

            while (_range < 128)
            {
                _range <<= 1;
                _value <<= 1;
                if (--_bitsLeft == 0)
                {
                    _value |= Next();
                    _bitsLeft = 8;
                }
            }

            return bit;
        }

        public int ReadLiteral(int bits)
        {
            var value = 0;
            while (bits-- > 0) value = (value << 1) + ReadBit(128);
            return value;
        }

        /// <summary>按树遍历取符号：正数继续内部节点，非正数取反为叶子值。</summary>
        public int ReadTree(ReadOnlySpan<sbyte> tree, ReadOnlySpan<byte> probabilities)
        {
            var index = 0;
            while (true)
            {
                index = tree[index + ReadBit(probabilities[index >> 1])];
                if (index <= 0) return -index;
            }
        }
    }

    private static readonly byte[] ScanOrder =
        [0, 1, 4, 8, 5, 2, 3, 6, 9, 12, 13, 10, 7, 11, 14, 15];

    /// <summary>逐宏块跑一遍 token 解码，返回每宏块开始时的位偏移。</summary>
    public static (int[] StartBits, bool Failed) Run(
        byte[] payload,
        int partitionOffset,
        int partitionLength,
        byte[] coeffProbs,
        (bool Skip, int YMode, int UvMode)[] mbModes,
        int mbColumns)
    {
        var reader = new ProbeBoolDecoder(payload, partitionOffset, partitionLength);
        var startBits = new int[mbModes.Length];

        var leftY = new byte[4];
        var leftU = new byte[2];
        var leftV = new byte[2];
        var aboveY = new byte[mbColumns * 4];
        var aboveU = new byte[mbColumns * 2];
        var aboveV = new byte[mbColumns * 2];
        var aboveY2 = new byte[mbColumns];
        byte leftY2 = 0;

        for (var mb = 0; mb < mbModes.Length; mb++)
        {
            // 生产 DecodeFrame 在每个宏块行开始时清 left 上下文（RFC 6386 13.3 的行首重置）。
            // 对拍器最初漏了这一步，导致第 1 行起上下文继承上一行末尾值，消费量偏大。
            if (mb % mbColumns == 0)
            {
                Array.Clear(leftY);
                Array.Clear(leftU);
                Array.Clear(leftV);
                leftY2 = 0;
            }

            startBits[mb] = reader.BitsConsumed;
            var column = mb % mbColumns;
            var (skip, yMode, _) = mbModes[mb];

            if (skip)
            {
                Array.Clear(leftY);
                Array.Clear(leftU);
                Array.Clear(leftV);
                Array.Clear(aboveY, column * 4, 4);
                Array.Clear(aboveU, column * 2, 2);
                Array.Clear(aboveV, column * 2, 2);
                Array.Clear(aboveY2, column, 1);
                leftY2 = 0;
                continue;
            }

            var hasY2 = yMode != 4;
            if (hasY2)
            {
                var nonzero = DecodeBlock(reader, coeffProbs, 1, 0, leftY2 + aboveY2[column]);
                leftY2 = nonzero ? (byte)1 : (byte)0;
                aboveY2[column] = leftY2;
            }

            for (var by = 0; by < 4; by++)
            {
                for (var bx = 0; bx < 4; bx++)
                {
                    var plane = hasY2 ? 0 : 3;
                    var first = hasY2 ? 1 : 0;
                    var context = leftY[by] + aboveY[column * 4 + bx];
                    var nonzero = DecodeBlock(reader, coeffProbs, plane, first, context);
                    leftY[by] = nonzero ? (byte)1 : (byte)0;
                    aboveY[column * 4 + bx] = leftY[by];
                }
            }

            for (var chroma = 0; chroma < 2; chroma++)
            {
                var left = chroma == 0 ? leftU : leftV;
                var above = chroma == 0 ? aboveU : aboveV;
                for (var j = 0; j < 4; j++)
                {
                    var bx = j & 1;
                    var by = j >> 1;
                    var context = left[by] + above[column * 2 + bx];
                    var nonzero = DecodeBlock(reader, coeffProbs, 2, 0, context);
                    left[by] = nonzero ? (byte)1 : (byte)0;
                    above[column * 2 + bx] = left[by];
                }
            }

            if (reader.Failed) break;
        }

        return (startBits, reader.Failed);
    }

    /// <summary>隔离实验：用生产的布尔解码器 + 本对拍器的系数块解码，判断差异在解码器还是块解码。</summary>
    public static (int[] StartBits, bool Failed) RunWithProductionDecoder(
        byte[] payload,
        int partitionOffset,
        int partitionLength,
        byte[] coeffProbs,
        (bool Skip, int YMode, int UvMode)[] mbModes,
        int mbColumns)
    {
        var reader = new ImgCs.Codecs.Webp.Vp8.Vp8BoolDecoder(payload, partitionOffset, partitionLength);
        var startBits = new int[mbModes.Length];

        var leftY = new byte[4];
        var leftU = new byte[2];
        var leftV = new byte[2];
        var aboveY = new byte[mbColumns * 4];
        var aboveU = new byte[mbColumns * 2];
        var aboveV = new byte[mbColumns * 2];
        var aboveY2 = new byte[mbColumns];
        byte leftY2 = 0;

        for (var mb = 0; mb < mbModes.Length; mb++)
        {
            // 生产 DecodeFrame 在每个宏块行开始时清 left 上下文（RFC 6386 13.3 的行首重置）。
            // 对拍器最初漏了这一步，导致第 1 行起上下文继承上一行末尾值，消费量偏大。
            if (mb % mbColumns == 0)
            {
                Array.Clear(leftY);
                Array.Clear(leftU);
                Array.Clear(leftV);
                leftY2 = 0;
            }

            startBits[mb] = reader.BitsConsumed;
            var column = mb % mbColumns;
            var (skip, yMode, _) = mbModes[mb];

            if (skip)
            {
                Array.Clear(leftY);
                Array.Clear(leftU);
                Array.Clear(leftV);
                Array.Clear(aboveY, column * 4, 4);
                Array.Clear(aboveU, column * 2, 2);
                Array.Clear(aboveV, column * 2, 2);
                Array.Clear(aboveY2, column, 1);
                leftY2 = 0;
                continue;
            }

            var hasY2 = yMode != 4;
            if (hasY2)
            {
                var nonzero = DecodeBlockProd(reader, coeffProbs, 1, 0, leftY2 + aboveY2[column]);
                leftY2 = nonzero ? (byte)1 : (byte)0;
                aboveY2[column] = leftY2;
            }

            for (var by = 0; by < 4; by++)
            {
                for (var bx = 0; bx < 4; bx++)
                {
                    var plane = hasY2 ? 0 : 3;
                    var first = hasY2 ? 1 : 0;
                    var context = leftY[by] + aboveY[column * 4 + bx];
                    var nonzero = DecodeBlockProd(reader, coeffProbs, plane, first, context);
                    leftY[by] = nonzero ? (byte)1 : (byte)0;
                    aboveY[column * 4 + bx] = leftY[by];
                }
            }

            for (var chroma = 0; chroma < 2; chroma++)
            {
                var left = chroma == 0 ? leftU : leftV;
                var above = chroma == 0 ? aboveU : aboveV;
                for (var j = 0; j < 4; j++)
                {
                    var bx = j & 1;
                    var by = j >> 1;
                    var context = left[by] + above[column * 2 + bx];
                    var nonzero = DecodeBlockProd(reader, coeffProbs, 2, 0, context);
                    left[by] = nonzero ? (byte)1 : (byte)0;
                    above[column * 2 + bx] = left[by];
                }
            }

            if (reader.Failed) break;
        }

        return (startBits, reader.Failed);
    }

    private static bool DecodeBlockProd(ImgCs.Codecs.Webp.Vp8.Vp8BoolDecoder reader, byte[] coeffProbs, int blockType, int firstCoefficient, int context)
    {
        var hasCoefficients = false;
        var previousWasZero = false;
        var baseIndex = blockType * 264 + context * 11;

        for (var position = firstCoefficient; position < 16; position++)
        {
            var band = Vp8Tables.CoeffBands[position];
            var probabilities = coeffProbs.AsSpan(baseIndex + band * 33, 11);
            int token;
            if (previousWasZero)
            {
                var index = 2;
                while (true)
                {
                    index = Vp8Tables.CoeffTree[index + reader.ReadBit(probabilities[index >> 1])];
                    if (index <= 0)
                    {
                        token = -index;
                        break;
                    }
                }
            }
            else
            {
                token = ReadTreeProd(reader, Vp8Tables.CoeffTree, probabilities);
            }

            if (token == 11) break;

            var value = 0;
            if (token != 0)
            {
                hasCoefficients = true;
                value = token switch
                {
                    1 => 1,
                    2 => 2,
                    3 => 3,
                    4 => 4,
                    5 => 5 + ReadExtraProd(reader, Vp8Tables.Pcat1),
                    6 => 7 + ReadExtraProd(reader, Vp8Tables.Pcat2),
                    7 => 11 + ReadExtraProd(reader, Vp8Tables.Pcat3),
                    8 => 19 + ReadExtraProd(reader, Vp8Tables.Pcat4),
                    9 => 35 + ReadExtraProd(reader, Vp8Tables.Pcat5),
                    _ => 67 + ReadExtraProd(reader, Vp8Tables.Pcat6),
                };

                if (reader.ReadBit(128) != 0) value = -value;
            }

            context = Math.Min(Math.Abs(value), 2);
            baseIndex = blockType * 264 + context * 11;
            previousWasZero = value == 0;
        }

        return hasCoefficients;
    }

    private static int ReadTreeProd(ImgCs.Codecs.Webp.Vp8.Vp8BoolDecoder reader, ReadOnlySpan<sbyte> tree, ReadOnlySpan<byte> probabilities)
    {
        var index = 0;
        while (true)
        {
            index = tree[index + reader.ReadBit(probabilities[index >> 1])];
            if (index <= 0) return -index;
        }
    }

    private static int ReadExtraProd(ImgCs.Codecs.Webp.Vp8.Vp8BoolDecoder reader, ReadOnlySpan<byte> probabilities)
    {
        var value = 0;
        foreach (var probability in probabilities) value += value + reader.ReadBit(probability);
        return value;
    }

    /// <summary>解一个系数块，返回是否存在非零系数。与生产实现独立，按 RFC 6386 13.3 直译。</summary>
    private static bool DecodeBlock(ProbeBoolDecoder reader, byte[] coeffProbs, int blockType, int firstCoefficient, int context)
    {
        var hasCoefficients = false;
        var previousWasZero = false;
        var baseIndex = blockType * 264 + context * 11;

        for (var position = firstCoefficient; position < 16; position++)
        {
            var band = Vp8Tables.CoeffBands[position];
            var probabilities = coeffProbs.AsSpan(baseIndex + band * 33, 11);
            int token;
            if (previousWasZero)
            {
                // 前一个系数为 0 时跳过 EOB 分支，从 index=2 起遍历
                var index = 2;
                while (true)
                {
                    index = Vp8Tables.CoeffTree[index + reader.ReadBit(probabilities[index >> 1])];
                    if (index <= 0)
                    {
                        token = -index;
                        break;
                    }
                }
            }
            else
            {
                token = reader.ReadTree(Vp8Tables.CoeffTree, probabilities);
            }

            if (token == 11) break;

            var value = 0;
            if (token != 0)
            {
                hasCoefficients = true;
                value = token switch
                {
                    1 => 1,
                    2 => 2,
                    3 => 3,
                    4 => 4,
                    5 => 5 + ReadExtra(reader, Vp8Tables.Pcat1),
                    6 => 7 + ReadExtra(reader, Vp8Tables.Pcat2),
                    7 => 11 + ReadExtra(reader, Vp8Tables.Pcat3),
                    8 => 19 + ReadExtra(reader, Vp8Tables.Pcat4),
                    9 => 35 + ReadExtra(reader, Vp8Tables.Pcat5),
                    _ => 67 + ReadExtra(reader, Vp8Tables.Pcat6),
                };

                if (reader.ReadBit(128) != 0) value = -value;
            }

            _ = ScanOrder[position];
            context = Math.Min(Math.Abs(value), 2);
            baseIndex = blockType * 264 + context * 11;
            previousWasZero = value == 0;
        }

        return hasCoefficients;
    }

    private static int ReadExtra(ProbeBoolDecoder reader, ReadOnlySpan<byte> probabilities)
    {
        var value = 0;
        foreach (var probability in probabilities) value += value + reader.ReadBit(probability);
        return value;
    }
}
