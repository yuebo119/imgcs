namespace ImgCs.Codecs.Webp;

/// <summary>
/// 规范前缀码：按码长与符号序构造；单叶子树不消费位。
/// 码长 ≤ 8 的符号走 8 位快表（表按 LSB 原始值索引，运行时无需反转位序），
/// 码长 9–15 从第 9 位继续逐位，段尾不足 8 位时退回完整逐位路径。
/// </summary>
internal sealed class Vp8lHuffman
{
    private const uint FastMiss = 0;

    private readonly int[] _counts = new int[16];
    private readonly int[] _firstCode = new int[16];
    private readonly int[] _firstSymbol = new int[16];
    private readonly int[] _symbols;
    private readonly bool _single;
    private readonly int _singleSymbol;

    /// <summary>快表项 = symbol | (length &lt;&lt; 16)；0 表示码长 &gt; 8 或非法。</summary>
    private readonly uint[] _fast = new uint[256];

    private Vp8lHuffman(int[] symbols, int[] counts, int singleSymbol)
    {
        _symbols = symbols;
        Array.Copy(counts, _counts, 16);
        _single = singleSymbol >= 0;
        _singleSymbol = singleSymbol;

        var code = 0;
        var index = 0;
        for (var length = 1; length <= 15; length++)
        {
            _firstCode[length] = code;
            _firstSymbol[length] = index;
            code += counts[length];
            index += counts[length];
            code <<= 1;
        }

        if (_single) return;

        // T-F13：快表按码长直填。码长 L 的符号其码字（LSB 序）低 L 位固定、高位任意，
        // 把该码字作为起点按 1<<L 步进写满快表；替代对 256 个 raw 各跑一遍 DecodeUpTo8
        // （每项最多 8 次循环）。条目语义不变：symbol | (L << 16)，0 仍表示未命中。
        for (var length = 1; length <= 8; length++)
        {
            var count = counts[length];
            if (count == 0) continue;
            var firstSymbol = _firstSymbol[length];
            var firstCode = _firstCode[length];
            var step = 1 << length;
            for (var i = 0; i < count; i++)
            {
                var entry = (uint)symbols[firstSymbol + i] | ((uint)length << 16);
                var raw = ReverseBits(firstCode + i, length);
                for (var slot = raw; slot < 256; slot += step) _fast[slot] = entry;
            }
        }
    }

    public static Vp8lHuffman? Build(ReadOnlySpan<byte> codeLengths)
    {
        var stamp = Vp8lDecoder.ProfileMetaSplit ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
        var counts = new int[16];
        var nonzero = 0;
        var singleSymbol = -1;
        for (var i = 0; i < codeLengths.Length; i++)
        {
            var length = codeLengths[i];
            if (length == 0) continue;
            if (length > 15) return null;
            counts[length]++;
            nonzero++;
            singleSymbol = i;
        }

        if (nonzero == 0) return null;

        // 审计修复（2026-12-14）：规范前缀码要求逐长度满足 Kraft 上界；
        // 超订阅码长表曾静默构造冲突快表并解出错误符号。逐长度校验后拒绝。
        var codeSpace = 0;
        for (var length = 1; length <= 15; length++)
        {
            if (codeSpace + counts[length] > (1 << length)) return null;
            codeSpace = (codeSpace + counts[length]) << 1;
        }

        var symbols = new int[nonzero];

        // T-F13：符号收集改计数排序（一次遍历 + 桶偏移），替代 15×N 双层遍历；
        // 同码长内仍按符号升序，码字分配与旧版一致。
        Span<int> offsets = stackalloc int[16];
        var offset = 0;
        for (var length = 1; length <= 15; length++)
        {
            offsets[length] = offset;
            offset += counts[length];
        }

        for (var symbol = 0; symbol < codeLengths.Length; symbol++)
        {
            var length = codeLengths[symbol];
            if (length == 0) continue;
            symbols[offsets[length]++] = symbol;
        }

        var table = new Vp8lHuffman(symbols, counts, nonzero == 1 ? singleSymbol : -1);
        if (Vp8lDecoder.ProfileMetaSplit)
        {
            Vp8lDecoder.MetaBuildMs += Vp8lDecoder.EntropyTick(stamp);
            Vp8lDecoder.MetaBuildCalls++;
        }
        return table;
    }

    /// <summary>把 LSB 序的 8 位反转为 MSB 序：码字按 MSB 布局比较 firstCode。</summary>
    private static int Reverse8(int value)
    {
        value = ((value & 0xF0) >> 4) | ((value & 0x0F) << 4);
        value = ((value & 0xCC) >> 2) | ((value & 0x33) << 2);
        value = ((value & 0xAA) >> 1) | ((value & 0x55) << 1);
        return value;
    }

    /// <summary>把长度 <paramref name="length"/> 的 MSB 序码字反转为 LSB 序（快表按 LSB 原始值索引）。</summary>
    private static int ReverseBits(int value, int length)
    {
        var result = 0;
        for (var i = 0; i < length; i++)
        {
            result = (result << 1) | (value & 1);
            value >>= 1;
        }

        return result;
    }

    /// <summary>
    /// 解码一个符号。超快路径（single 直返 / 8 位快表命中）保持最小体量强制内联，
    /// 其余（码长 &gt; 8 逐位续解 / 段尾不足 8 位 / 补位）拆到 <see cref="DecodeSlow"/>。
    /// 拆分依据（2026-11-29 JitDisasm）：拆分前主循环 DecodeImage 汇编里五个 Decode
    /// 调用点全部是真实 call（方法体含慢路径循环与 PhaseTrace 检查超出内联预算）；
    /// 诊断统计（HuffmanMissCount）随慢路径下沉，命中率改由总符号数减 miss 推导。
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    public int Decode(ref Vp8lBitReader bits)
    {
        if (_single) return _singleSymbol;

        if (bits.HasBits(8))
        {
            var entry = _fast[bits.PeekLsb8() & 0xFF];
            if (entry != FastMiss)
            {
                bits.Consume((int)(entry >> 16));
                return (int)(entry & 0xFFFF);
            }

            return DecodeLong(ref bits, bits.PeekLsb8());
        }

        return DecodeTail(ref bits);
    }

    /// <summary>长码路径：缓冲已有 ≥8 位且 8 位快表未命中（码长 &gt; 8），从第 9 位续解。不内联。</summary>
    private int DecodeLong(ref Vp8lBitReader bits, int raw)
    {
        if (Vp8lDecoder.PhaseTrace) Vp8lDecoder.HuffmanMissCount++;

        bits.Consume(8);
        var longCode = Reverse8(raw & 0xFF);
        for (var length = 9; length <= 15; length++)
        {
            if (!bits.TryReadBit(out var nextBit)) return -1;
            longCode = (longCode << 1) | nextBit;
            var limit = _firstCode[length] + _counts[length];
            if (longCode < limit)
            {
                var index = _firstSymbol[length] + longCode - _firstCode[length];
                return index < _symbols.Length ? _symbols[index] : -1;
            }
        }

        return -1;
    }

    /// <summary>段尾路径：缓冲不足 8 位，先尝试补位（补足后仍走快表与长码），补不了才逐位解。不内联。</summary>
    private int DecodeTail(ref Vp8lBitReader bits)
    {
        if (bits.TryPeekBits(8, out var raw))
        {
            var entry = _fast[raw & 0xFF];
            if (entry != FastMiss)
            {
                bits.Consume((int)(entry >> 16));
                return (int)(entry & 0xFFFF);
            }

            return DecodeLong(ref bits, raw);
        }

        // 段尾不足 8 位：完整逐位路径。位耗尽视为流截断，返回 -1（审计修复 2026-12-14：
        // 旧实现补零续拼，可能拼出伪命中并静默产出错误像素）。
        var code = 0;
        for (var length = 1; length <= 15; length++)
        {
            if (!bits.TryReadBit(out var bit)) return -1;
            code = (code << 1) | bit;
            var limit = _firstCode[length] + _counts[length];
            if (code < limit)
            {
                var index = _firstSymbol[length] + code - _firstCode[length];
                return index < _symbols.Length ? _symbols[index] : -1;
            }
        }

        return -1;
    }
}
