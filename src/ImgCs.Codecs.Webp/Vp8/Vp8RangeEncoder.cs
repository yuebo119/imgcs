namespace ImgCs.Codecs.Webp.Vp8;

/// <summary>
/// VP8 布尔算术编码器，与 <c>Vp8BoolDecoder</c> 严格对偶（RFC 6386 §7.3 参考形态）。
/// 32 位 bottom 累加器 + range + bit_count（从 24 递减）；每次归一化位移一位，
/// bit_count 归零时刷出最高字节。
/// </summary>
internal sealed class Vp8RangeEncoder
{
    private readonly byte[] _output;
    private int _position;
    private uint _range;
    private uint _bottom;
    private int _bitCount;

    public Vp8RangeEncoder(byte[] output, int offset)
    {
        _output = output;
        _position = offset;
        _range = 255;
        _bottom = 0;
        _bitCount = 24;
    }

    /// <summary>已写出字节数（不含尚未刷出的尾部）。</summary>
    public int Position => _position;

    /// <summary>写出缓冲耗尽（调用方的容量预算不足，编码产物不完整）。</summary>
    public bool Overflowed => _overflow;

    private bool _overflow;

    public void WriteBit(int probability, int bit)
    {
        var range = _range;
        var bottom = _bottom;
        var bitCount = _bitCount;

        var split = 1 + (((range - 1) * (uint)probability) >> 8);
        if (bit != 0)
        {
            bottom += split;
            range -= split;
        }
        else
        {
            range = split;
        }

        while (range < 128)
        {
            range <<= 1;

            if ((bottom & 0x80000000u) != 0)
            {
                AddOneToOutput();
            }

            bottom <<= 1;

            if (--bitCount == 0)
            {
                if (_position < _output.Length)
                {
                    _output[_position++] = (byte)(bottom >> 24);
                }
                else
                {
                    _overflow = true;
                }

                bottom &= 0x00FFFFFFu;
                bitCount = 8;
            }
        }

        _range = range;
        _bottom = bottom;
        _bitCount = bitCount;
    }

    public void WriteLiteral(int bits, int value)
    {
        while (bits-- > 0)
        {
            WriteBit(128, (value >> bits) & 1);
        }
    }

    /// <summary>写量化器增量：1 位标志 + 4 位幅度 + 1 位符号。</summary>
    public void WriteDelta(int delta)
    {
        WriteBit(128, delta != 0 ? 1 : 0);
        if (delta == 0)
        {
            return;
        }

        WriteLiteral(4, Math.Abs(delta));
        WriteBit(128, delta < 0 ? 1 : 0);
    }

    /// <summary>
    /// 按树写出一个符号。树为负值叶、非负值为子节点下标（RFC 6386 通用树形态）；
    /// 从根开始，判断目标值落在左子树还是右子树并写出对应位。
    /// 左右都可能同时是叶（如系数树的 token 3/4 节点），故必须按子树包含关系判定而非看单侧。
    /// </summary>
    public void WriteTree(ReadOnlySpan<sbyte> tree, ReadOnlySpan<byte> probabilities, int value)
        => WriteTree(tree, probabilities, value, 0);

    /// <summary>从 <paramref name="startIndex"/> 起写树（跳过前系数为零时的 EOB 分支）。</summary>
    public void WriteTree(ReadOnlySpan<sbyte> tree, ReadOnlySpan<byte> probabilities, int value, int startIndex)
    {
        var index = startIndex;
        while (true)
        {
            var left = tree[index];
            var right = tree[index + 1];
            var goLeft = SubtreeContains(tree, left, value);
            WriteBit(probabilities[index >> 1], goLeft ? 0 : 1);
            index = goLeft ? left : right;
            if (index <= 0)
            {
                break;
            }
        }
    }

    /// <summary>刷出尾部（RFC 6386 §7.3 flush_bool_encoder）：先处理末位进位，再补齐 4 字节。</summary>
    public int Flush()
    {
        var c = _bitCount;
        var v = _bottom;

        if ((v & (1u << (32 - c))) != 0)
        {
            AddOneToOutput();
        }

        v <<= c & 7;
        c >>= 3;
        while (--c >= 0)
        {
            v <<= 8;
        }

        c = 4;
        while (--c >= 0)
        {
            if (_position < _output.Length)
            {
                _output[_position++] = (byte)(v >> 24);
            }
            else
            {
                _overflow = true;
            }

            v <<= 8;
        }

        return _position;
    }

    /// <summary>进位传播：从最后一个已写字节往回找非 0xFF 位置加一，中间 0xFF 全部归零。</summary>
    private void AddOneToOutput()
    {
        var q = _position - 1;
        while (q >= 0 && _output[q] == 0xFF)
        {
            _output[q] = 0;
            q--;
        }

        if (q >= 0)
        {
            _output[q]++;
        }
    }

    private static bool SubtreeContains(ReadOnlySpan<sbyte> tree, int index, int value)
    {
        if (index <= 0)
        {
            return -index == value;
        }

        return SubtreeContains(tree, tree[index], value) || SubtreeContains(tree, tree[index + 1], value);
    }
}
