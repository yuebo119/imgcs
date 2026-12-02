namespace ImgCs.Codecs.Webp.Vp8;

/// <summary>VP8 布尔算术解码器（RFC 6386 第 7 节）。</summary>
internal sealed class Vp8BoolDecoder
{
    private readonly byte[] _data;
    private readonly int _end;
    private readonly int _startOffset;
    private int _position;
    private uint _range;
    private uint _value;
    private int _bitCount;

    public Vp8BoolDecoder(byte[] data, int offset, int length)
    {
        _data = data;
        _end = Math.Min(data.Length, offset + Math.Max(0, length));
        _startOffset = offset;
        _position = offset;
        _range = 255;
        _value = (uint)(ReadByte() << 8);
        _value |= ReadByte();
    }

    public bool Failed { get; private set; }

    /// <summary>已消费位数（含构造时预读的 16 位）：可与分区长度对账，判断 token 流是否错位。</summary>
    public int BitsConsumed => ((_position - _startOffset) * 8) - _bitCount;

    /// <summary>
    /// `ReadBit` 调用次数：单调递增且无归一化抖动，用于逐块精确对账
    /// （`BitsConsumed` 在读字节时会跳变 ±8）。
    /// AggressiveInlining get/set（2026-11-29 汇编级简化）：JitDisasm 显示 PhaseTrace
    /// 检查内的 ReadCount++ 是 get/set 两次 call。
    /// </summary>
    public int ReadCount
    {
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        get;
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        private set;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private uint ReadByte()
    {
        if (_position >= _end)
        {
            Failed = true;
            return 0;
        }

        return _data[_position++];
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    public int ReadBit(int probability)
    {
        if (Vp8Decoder.PhaseTrace) ReadCount++;
        if (Vp8Decoder.ProfileBoolSplit)
        {
            Vp8Decoder.ProbHistogram[probability]++;
            if (probability == Vp8Decoder.ProbLastValue) Vp8Decoder.ProbSameRun++;
            else
            {
                if (Vp8Decoder.ProbLastValue == 128 && Vp8Decoder.ProbSameRun >= 2) Vp8Decoder.Prob128RunBits += Vp8Decoder.ProbSameRun;
                Vp8Decoder.ProbLastValue = probability;
                Vp8Decoder.ProbSameRun = 1;
            }
        }

        // 汇编级简化（2026-11-29，JitDisasm 驱动）：_range/_value/_bitCount 提为局部。
        // JitDisasm 显示 ref class 字段原先每 bit 多次堆内存移位（shl dword ptr [rax+0x1C]）；
        // 局部化后 ReadByte 调用前全部寄存器操作，方法末尾一次写回。
        var range = _range;
        var value = _value;
        var bitCount = _bitCount;

        var split = 1 + (((range - 1) * (uint)probability) >> 8);
        var bigSplit = split << 8;

        // 位取值改掩码选择：算术编码的位在设计上约 50/50，这个分支的误预测率接近一半。
        // 三元编译为 setcc，取 0/1 后展开成全 0/全 1 掩码，两条更新路径合成一条。
        var take = value >= bigSplit ? 1u : 0u;
        var mask = 0u - take;
        range = ((range - split) & mask) | (split & ~mask);
        value -= bigSplit & mask;

        // 归一化：range ∈ [1, 255]，左移到 [128, 255] 所需次数 = 8 - 位长 = 前导零数 - 24。
        // 原形态的 while 循环次数由 range 决定、不可预测；这里一次算出，循环消失。
        var shift = System.Numerics.BitOperations.LeadingZeroCount(range) - 24;
        range <<= shift;
        var total = bitCount + shift;
        if (total < 8)
        {
            value <<= shift;
            bitCount = total;
        }
        else
        {
            // 与逐位形态等价：先移到字节边界并装载一字节，再把剩余位移完
            // （shift ≤ 7 且 _bitCount ≤ 7，故 total ≤ 14，至多装载一次）
            var before = 8 - bitCount;
            value = (value << before) | ReadByte();
            value <<= total - 8;
            bitCount = total - 8;
        }

        _range = range;
        _value = value;
        _bitCount = bitCount;

        return (int)take;
    }

    public int ReadLiteral(int bits)
    {
        var value = 0;
        while (bits-- > 0) value = (value << 1) + ReadBit128();
        return value;
    }

    /// <summary>
    /// prob=128 特化（符号位与 ReadLiteral 用）：split = 1 + (((range - 1) * 128) &gt;&gt; 8)
    /// 精确等价于 (range &gt;&gt; 1) + (range &amp; 1)（range ∈ [128,255] 穷举一致），
    /// 消去链上 imul 的 3 周期延迟。取证（2026-11-29）：判定流 ReadBit 中 prob=128
    /// 单点占 11–16%（符号位 18.4% 段 + ReadLiteral），连续段仅 0.7% 故不做段批量。
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    public int ReadBit128()
    {
        if (Vp8Decoder.PhaseTrace) ReadCount++;

        var range = _range;
        var value = _value;
        var bitCount = _bitCount;

        var split = (range >> 1) + (range & 1);
        var bigSplit = split << 8;

        var take = value >= bigSplit ? 1u : 0u;
        var mask = 0u - take;
        range = ((range - split) & mask) | (split & ~mask);
        value -= bigSplit & mask;

        var shift = System.Numerics.BitOperations.LeadingZeroCount(range) - 24;
        range <<= shift;
        var total = bitCount + shift;
        if (total < 8)
        {
            value <<= shift;
            bitCount = total;
        }
        else
        {
            var before = 8 - bitCount;
            value = (value << before) | ReadByte();
            value <<= total - 8;
            bitCount = total - 8;
        }

        _range = range;
        _value = value;
        _bitCount = bitCount;

        return (int)take;
    }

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
