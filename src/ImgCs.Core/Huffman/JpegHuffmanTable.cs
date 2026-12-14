// JPEG 标准 Huffman 表（T.81 Annex C）：由 BITS/HUFFVAL 构造规范码，含 9 位快表。
// 单表 ushort 形态（2026-11-26）：三套容器 _fast / _bounds / _values 一次生成、全链路只读，
// 慢路径所需的 minCode / maxCode / valuePointer 三段各 17 项压进同一个 ushort[]，
// 替代旧形态的三个 int[]（_maxCode / _minCode / _valuePointer）。
using System.Runtime.CompilerServices;

namespace ImgCs.Core.Huffman;

/// <summary>
/// 单张 Huffman 表。构造后只读，可跨线程共享（NFR-05）。
/// </summary>
internal sealed class JpegHuffmanTable
{
    /// <summary>快表位宽：常见码长集中在 2 至 9 位。</summary>
    public const int FastBits = 9;
    private const int FastSize = 1 << FastBits;

    /// <summary>慢路径边界段长度：17 个码长（0 号位未用，与 1..16 对齐）。</summary>
    internal const int BoundSlots = 17;

    /// <summary>无码标记：该码长没有码字（ushort 无 -1，用 0xFFFF 代替）。</summary>
    internal const ushort NoCode = 0xFFFF;

    /// <summary>寄存器驻留 AC 解码开关（A/B 后置 true 为生产形态；false 仅作对照保留）。</summary>
    public static bool AcInlineEnabled = true;

    /// <summary>快表：高 8 位为符号、低 8 位为码长，0 表示未命中（合法条目的码长 ≥ 1，不会与 0 混淆）。</summary>
    private readonly ushort[] _fast;

    /// <summary>
    /// 慢路径边界（3 段 × 17 项，一次生成后只读）：
    /// [0..16] minCode、[17..33] maxCode、[34..50] valuePointer。
    /// </summary>
    private readonly ushort[] _bounds;

    /// <summary>按码长顺序排列的符号表。</summary>
    private readonly byte[] _values;

    private JpegHuffmanTable(ushort[] fast, ushort[] bounds, byte[] values)
    {
        _fast = fast;
        _bounds = bounds;
        _values = values;
    }

    /// <summary>寄存器驻留解码用：只读快表（高 8 位符号、低 8 位码长）。</summary>
    internal ReadOnlySpan<ushort> FastTable
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _fast;
    }

    /// <summary>寄存器驻留解码用：只读慢路径边界（minCode/maxCode/valuePointer 三段）。</summary>
    internal ReadOnlySpan<ushort> BoundsTable
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _bounds;
    }

    /// <summary>寄存器驻留解码用：只读符号表。</summary>
    internal ReadOnlySpan<byte> ValuesTable
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _values;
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

        var fast = new ushort[FastSize];
        var bounds = new ushort[BoundSlots * 3];
        for (var i = 0; i < BoundSlots; i++)
        {
            bounds[i] = NoCode;              // minCode
            bounds[BoundSlots + i] = NoCode; // maxCode
        }

        var code = 0;
        var valueIndex = 0;
        var maxLength = 0;
        for (var length = 1; length <= 16; length++)
        {
            var count = counts[length - 1];
            if (count > 0)
            {
                // 逐长度上界（Kraft 不等式）：当前长度已分配的码字加本长度数量
                // 不得超过该长度的码空间 2^length。只查末尾总和的旧实现会放行
                // 短码超界或提前占满的表，生成含不可达符号的死表。
                if (code + count > (1 << length) - (length == 16 ? 1 : 0)) return null;

                bounds[length] = (ushort)code;
                bounds[BoundSlots + length] = (ushort)(code + count - 1);
                bounds[BoundSlots * 2 + length] = (ushort)valueIndex;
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
                                fast[index] = (ushort)((symbol << 8) | length);
                            }
                        }
                    }
                }

                code += count;
                valueIndex += count;
            }

            if (length < 16) code <<= 1;
        }

        // 码字空间必须留有余量：全 1 码（用于禁止码）不得成为合法码。
        if (code > (1 << 16) || maxLength == 0) return null;
        var max16 = bounds[BoundSlots + 16];
        if (max16 != NoCode && max16 >= 0xFFFF) return null;

        var table = new byte[total];
        values[..total].CopyTo(table);
        return new JpegHuffmanTable(fast, bounds, table);
    }

    /// <summary>解码一个符号。遇到标记边界或非法码返回 false。</summary>
    public bool TryDecode(ref EntropyBitReader bits, out int symbol)
    {
        symbol = 0;

        if (bits.TryPeekBits(FastBits, out var look))
        {
            var entry = _fast[look];
            if (entry != 0)
            {
                symbol = entry >> 8;
                bits.Consume(entry & 0xFF);
                return true;
            }
        }

        return TryDecodeSlow(ref bits, out symbol);
    }

    private bool TryDecodeSlow(ref EntropyBitReader bits, out int symbol)
    {
        symbol = 0;
        var code = 0;
        for (var length = 1; length <= 16; length++)
        {
            if (!bits.TryReadBit(out var bit)) return false;
            code = (code << 1) | bit;

            var max = _bounds[BoundSlots + length];
            if (max != NoCode && code <= max)
            {
                var min = _bounds[length];
                var pointer = _bounds[BoundSlots * 2 + length];
                var index = pointer + (code - min);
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
        var e1 = _fast[look1];
        if (e1 == 0) return 0;
        var v1 = e1 >> 8;
        var len1 = e1 & 0xFF;

        // 需要同时看到第二个符号的 9 位；位不够就退回单符号（不额外 refill 更多字节）
        if (!bits.TryPeekBits(len1 + FastBits, out var wide))
        {
            bits.Consume(len1);
            first = v1;
            return 1;
        }

        var look2 = wide & 0x1FF;
        var e2 = _fast[look2];
        if (e2 == 0)
        {
            bits.Consume(len1);
            first = v1;
            return 1;
        }

        bits.Consume(len1 + (e2 & 0xFF));
        first = v1;
        second = e2 >> 8;
        return 2;
    }

    /// <summary>
    /// 首扫段双符号预解（BL-126 / ledger 表 7，2026-11-29 第一百一十八轮接入）：一次宽 peek
    /// 同时解出两个码字与第一个的幅度位。位流布局（MSB 优先）：[码1 len1 位][幅1 size1 位][码2 ...]。
    /// 只在两个码字都命中 9 位快表、size1 &gt; 0（有幅度位）且第二符号位置不越过
    /// <paramref name="spectralEnd"/> 时返回 2 并消费 len1+size1+len2 位；symbol2 的幅度位未消费，
    /// 由调用方按序接着读。第二符号属于下一块（块尾自然结束无 EOB 时位流紧接下一块）或任何条件
    /// 不满足时返回 0 且不消费任何位（peek 不消费，回退安全）。
    /// AB 沙盒（24 轮交替末 6 轮中位，全链）：PhotoLike 0.952 正向，UiLow 1.003 / Gradient 1.009
    /// 噪声内，五语料无退化、产物逐字节一致。
    /// </summary>
    public int TryDecodeTwoFirstScan(ref EntropyBitReader bits, int currentK, int spectralEnd, out int symbol1, out int amplitude1, out int symbol2)
    {
        symbol1 = 0;
        amplitude1 = 0;
        symbol2 = 0;

        if (!bits.TryPeekBits(FastBits, out var look1)) return 0;
        var e1 = _fast[look1];
        if (e1 == 0) return 0;

        var len1 = e1 & 0xFF;
        symbol1 = e1 >> 8;
        var size1 = symbol1 & 0x0F;
        if (size1 == 0) return 0; // ZRL/EOB 无幅度位，不构成双符号形态

        if (!bits.TryPeekBits(len1 + size1 + FastBits, out var wide)) return 0;
        var e2 = _fast[wide & 0x1FF];
        if (e2 == 0) return 0;

        symbol2 = e2 >> 8;
        if ((symbol2 & 0x0F) == 0) return 0; // 第二符号是 ZRL/EOB（无幅度位），回退保语义

        // 第二符号位置 = 第一符号位置 + 1 + run2；越过段尾说明它属于下一块（块尾自然结束）
        var secondPosition = currentK + (symbol1 >> 4) + 1 + (symbol2 >> 4);
        if (secondPosition > spectralEnd) return 0;

        amplitude1 = (wide >> FastBits) & ((1 << size1) - 1);
        bits.Consume(len1 + size1 + (e2 & 0xFF));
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
            var max = _bounds[BoundSlots + length];
            if (max == NoCode) continue;
            var min = _bounds[length];
            var pointer = _bounds[BoundSlots * 2 + length];
            for (var code = min; code <= max; code++)
            {
                var index = pointer + (code - min);
                list.Add((length, code, _values[index]));
            }
        }

        return list;
    }
}
