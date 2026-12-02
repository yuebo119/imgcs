using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ImgCs.Codecs.Jpeg;

/// <summary>熵编码位写入：MSB 优先，0xFF 后插入 0x00。</summary>
internal ref struct JpegBitWriter
{
    private readonly Span<byte> _buffer;
    private int _position;
    private ulong _accumulator;
    private int _bitCount;

    public JpegBitWriter(Span<byte> buffer, int position)
    {
        _buffer = buffer;
        _position = position;
        _accumulator = 0;
        _bitCount = 0;
    }

    public readonly int Position => _position;

    /// <summary>诊断：位写入段累计 tick（仅 PhaseTrace 下累加）。</summary>
    internal static long WriteTicks;

    internal static bool ProfileWrites;

    /// <summary>
    /// 写入 <paramref name="count"/> 位。64 位累加器一次拼接，再按字节落盘（0xFF 后补 0x00）。
    /// 沙盒：200 万组真实量级 AC 符号 31.34 → 12.84 ms（2.44×，`--kernel jpeg-writebits`）。
    /// </summary>
    public void WriteBits(int value, int count)
    {
        if (count == 0) return;

        long writeStart = ProfileWrites ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;

        _accumulator = (_accumulator << count) | ((uint)value & ((1u << count) - 1));
        _bitCount += count;
        while (_bitCount >= 8)
        {
            _bitCount -= 8;
            var b = (byte)(_accumulator >> _bitCount);
            _buffer[_position++] = b;
            if (b == 0xFF) _buffer[_position++] = 0x00;
        }

        if (ProfileWrites) WriteTicks += System.Diagnostics.Stopwatch.GetTimestamp() - writeStart;
    }

    /// <summary>
    /// 批量写入一个块的码字：codes[i] 已把码字与振幅拼好，lens[i] 是总位数。
    /// 相比逐符号 WriteBits，省掉每符号的函数调用与重复的 count==0 检查；
    /// 落盘在 bits≥32 时一次写 4 字节（SWAR 查 0xFF），无 0xFF 时命中率约 98.4%。
    /// 汇编级简化（2026-11-29，JitDisasm 驱动）：①_accumulator/_bitCount/_position 提为局部
    /// 驻留寄存器（ref struct 字段原先每符号 3-4 次栈帧往返）；②codes/lens/_buffer 索引走
    /// Unsafe.Add（调用方保证 i&lt;count≤64 与 pos+4≤_buffer.Length，消每符号与每落盘字节的
    /// bounds check）；③4 字节整写用 ReverseEndianness + Unsafe.WriteUnaligned（一次 store
    /// 替代四次字节 store）。语义与产物与原实现逐字节一致。
    /// </summary>
    public void WriteBlock(scoped ReadOnlySpan<int> codes, scoped ReadOnlySpan<byte> lens, int count)
    {
        var wStart = ProfileWrites ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
        ref var codesRef = ref MemoryMarshal.GetReference(codes);
        ref var lensRef = ref MemoryMarshal.GetReference(lens);
        ref var bufRef = ref MemoryMarshal.GetReference(_buffer);
        var acc = _accumulator;
        var bits = _bitCount;
        var pos = _position;

        for (var i = 0; i < count; i++)
        {
            var length = Unsafe.Add(ref lensRef, i);
            // (uint) 中转是必要的：CS0675 拦截 int→ulong 的符号扩展，先转无符号再转 64 位
            var code = Unsafe.Add(ref codesRef, i);
            acc = (acc << length) | (ulong)(uint)(code & ((1 << length) - 1));
            bits += length;
            while (bits >= 32)
            {
                bits -= 32;
                var word = (uint)(acc >> bits);
                // 零字节检测：word 的 0xFF 字节取反后为 0x00；假阳性只影响速度不影响正确性
                var inverted = ~word;
                if (((inverted - 0x01010101u) & ~inverted & 0x80808080u) == 0)
                {
                    Unsafe.WriteUnaligned(
                        ref Unsafe.Add(ref bufRef, pos),
                        BinaryPrimitives.ReverseEndianness(word));
                    pos += 4;
                }
                else
                {
                    for (var shift = 24; shift >= 0; shift -= 8)
                    {
                        var b = (byte)(word >> shift);
                        Unsafe.Add(ref bufRef, pos++) = b;
                        if (b == 0xFF) Unsafe.Add(ref bufRef, pos++) = 0x00;
                    }
                }
            }
        }

        _accumulator = acc;
        _bitCount = bits;
        _position = pos;

        if (ProfileWrites) WriteTicks += System.Diagnostics.Stopwatch.GetTimestamp() - wStart;
    }

    public void Flush()
    {
        while (_bitCount > 0) WriteBits(1, 1); // 用 1 填充到字节边界
    }
}

/// <summary>编码用 Huffman 表：规范码（MSB 优先写出）。</summary>
/// <remarks>
/// 汇编级简化（2026-11-30 ENC-N1，JitDisasm 驱动）：原形态 _codes(ushort[]) 与 _lengths(byte[])
/// 双数组，每符号两次 load（word + byte）且每次解引用数组各带一次 null check
/// （汇编 `cmp byte ptr [r9], r9b` ×2）。合并为单表 uint[]：一项 = (code &lt;&lt; 16) | length，
/// 每符号一次 32 位 load、一次 null check；length 兜底（未定义符号 length=1）移到建表期
/// 一次 256 项填充，热路径无 cmove。产物与原实现逐字节一致。
/// </remarks>
internal sealed class HuffmanEncodeTable
{
    private readonly uint[] _entries = new uint[256];

    private HuffmanEncodeTable()
    {
    }

    public static HuffmanEncodeTable Build(byte[] counts, byte[] values)
    {
        var table = new HuffmanEncodeTable();
        var code = 0;
        var index = 0;
        for (var length = 1; length <= 16; length++)
        {
            for (var i = 0; i < counts[length - 1]; i++)
            {
                if (index >= values.Length) break;
                var symbol = values[index++];
                table._entries[symbol] = ((uint)code << 16) | (uint)length;
                code++;
            }

            code <<= 1;
        }

        // 未定义符号：code=0、length 兜底 1（与原 LengthOf 的 cmove 同语义，移到建表期）
        for (var symbol = 0; symbol < 256; symbol++)
        {
            if ((table._entries[symbol] & 0xFFFF) == 0) table._entries[symbol] = 1;
        }

        return table;
    }

    /// <summary>符号对应的打包项（高 16 位码字、低 16 位码长）。</summary>
    /// <remarks>汇编级简化（2026-11-29 K9）：EncodeBlock 汇编显示每符号 CodeOf/LengthOf 各残留
    /// 一次 cmp+jae bounds check。符号值域由调用方保证（DC category ≤ 15、AC 符号 = run&lt;&lt;4|size ≤ 0xFF、
    /// ZRL/EOB 为 0xF0/0x00），表长 256 恒定，改 Unsafe.Add 消去检查（GetArrayDataReference 是 JIT intrinsic）。
    /// 2026-11-30 ENC-N1：双表合并后每次取用只剩一次 load 与一次数组引用 null check。</remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public uint EntryOf(int symbol) =>
        Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_entries), symbol);
}
