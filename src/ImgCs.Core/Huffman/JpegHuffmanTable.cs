// JPEG 标准 Huffman 表（T.81 Annex C）：由 BITS/HUFFVAL 构造规范码，含 9 位快表。
namespace ImgCs.Core.Huffman;

/// <summary>
/// 单张 Huffman 表。构造后只读，可跨线程共享（NFR-05）。
/// </summary>
internal sealed class JpegHuffmanTable
{
    /// <summary>快表位宽：常见码长集中在 2 至 9 位，命中率高于 99%。</summary>
    public const int FastBits = 9;
    private const int FastSize = 1 << FastBits;

    private readonly int[] _maxCode;     // 每个码长的最大码值，-1 表示该长度无码
    private readonly int[] _valuePointer; // 每个码长在 _values 中的起始下标
    private readonly int[] _minCode;      // 每个码长的最小码值
    private readonly byte[] _values;
    private readonly short[] _fastSymbol; // 快表：符号，-1 表示未命中
    private readonly byte[] _fastLength;  // 快表：码长

    private JpegHuffmanTable(int[] maxCode, int[] valuePointer, int[] minCode, byte[] values, short[] fastSymbol, byte[] fastLength)
    {
        _maxCode = maxCode;
        _valuePointer = valuePointer;
        _minCode = minCode;
        _values = values;
        _fastSymbol = fastSymbol;
        _fastLength = fastLength;
    }

    /// <summary>
    /// 由 BITS（16 个长度的码数量）与 HUFFVAL 构造。返回 null 表示表非法：
    /// 码总数超过 256、或者码字空间超界（全 1 码）。
    /// </summary>
    public static JpegHuffmanTable? TryCreate(ReadOnlySpan<byte> counts, ReadOnlySpan<byte> values)
    {
        if (counts.Length != 16) return null;

        var total = 0;
        for (var i = 0; i < 16; i++) total += counts[i];
        if (total == 0 || total > 256 || values.Length < total) return null;

        var maxCode = new int[17];
        var valuePointer = new int[17];
        var minCode = new int[17];
        var fastSymbol = new short[FastSize];
        var fastLength = new byte[FastSize];
        Array.Fill(fastSymbol, (short)-1);

        var code = 0;
        var valueIndex = 0;
        var maxLength = 0;
        for (var length = 1; length <= 16; length++)
        {
            var count = counts[length - 1];
            if (count > 0)
            {
                minCode[length] = code;
                valuePointer[length] = valueIndex;
                maxCode[length] = code + count - 1;
                maxLength = length;

                if (length <= FastBits)
                {
                    var shift = FastBits - length;
                    var baseIndex = code << shift;
                    var span = 1 << shift;
                    for (var k = 0; k < count; k++)
                    {
                        var symbol = values[valueIndex + k];
                        for (var m = 0; m < span; m++)
                        {
                            var index = baseIndex + (k << shift) + m;
                            if (index < FastSize)
                            {
                                fastSymbol[index] = symbol;
                                fastLength[index] = (byte)length;
                            }
                        }
                    }
                }

                code += count;
                valueIndex += count;
            }
            else
            {
                maxCode[length] = -1;
            }

            if (length < 16) code <<= 1;
        }

        // 码字空间必须留有余量：全 1 码（用于禁止码）不得成为合法码。
        if (code > (1 << 16) || maxCode[16] >= (1 << 16) - 1) return null;
        if (maxLength == 0) return null;

        var table = new byte[total];
        values[..total].CopyTo(table);
        return new JpegHuffmanTable(maxCode, valuePointer, minCode, table, fastSymbol, fastLength);
    }

    /// <summary>解码一个符号。遇到标记边界或非法码返回 false。</summary>
    public bool TryDecode(ref EntropyBitReader bits, out int symbol)
    {
        symbol = 0;

        if (bits.TryPeekBits(FastBits, out var look))
        {
            var fast = _fastSymbol[look];
            if (fast >= 0)
            {
                symbol = fast;
                bits.Consume(_fastLength[look]);
                return true;
            }
        }

        var code = 0;
        for (var length = 1; length <= 16; length++)
        {
            if (!bits.TryReadBit(out var bit)) return false;
            code = (code << 1) | bit;

            var limit = _maxCode[length];
            if (limit >= 0 && code <= limit)
            {
                var index = _valuePointer[length] + (code - _minCode[length]);
                if ((uint)index >= (uint)_values.Length) return false;
                symbol = _values[index];
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 一次解两个符号：先 peek 不消费，两个都能在快表命中才一起提交；
    /// 第二个未命中时只提交第一个。返回实际解出的符号数（0/1/2）。
    /// 用于评估「多符号批量」是否值得接入（R2 唯一标注未实测的方向）。
    /// </summary>
    public int TryDecodeTwo(ref EntropyBitReader bits, out int first, out int second)
    {
        first = 0;
        second = 0;

        if (!bits.TryPeekBits(FastBits, out var look1)) return 0;
        var v1 = _fastSymbol[look1];
        if (v1 < 0) return 0;
        var len1 = _fastLength[look1];

        // 需要同时看到第二个符号的 9 位；位不够就退回单符号（不额外 refill 更多字节）
        if (!bits.TryPeekBits(len1 + FastBits, out var wide))
        {
            bits.Consume(len1);
            first = v1;
            return 1;
        }

        var look2 = wide & 0x1FF;
        var v2 = _fastSymbol[look2];
        if (v2 < 0)
        {
            bits.Consume(len1);
            first = v1;
            return 1;
        }

        bits.Consume(len1 + _fastLength[look2]);
        first = v1;
        second = v2;
        return 2;
    }

    /// <summary>接受任意长度的位串（用于禁止码测试）。</summary>
    public bool IsEmpty => _values.Length == 0;

    /// <summary>导出规范码（诊断用）：(码长, 码字右对齐, 符号) 列表。</summary>
    public List<(int Length, int Code, int Symbol)> DumpCodes()
    {
        var list = new List<(int, int, int)>();
        for (var length = 1; length <= 16; length++)
        {
            var min = _minCode[length];
            var max = _maxCode[length];
            if (max < 0) continue;
            for (var code = min; code <= max; code++)
            {
                var index = _valuePointer[length] + (code - min);
                list.Add((length, code, _values[index]));
            }
        }

        return list;
    }
}
