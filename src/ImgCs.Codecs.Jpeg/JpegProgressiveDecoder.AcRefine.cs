// 渐进式 JPEG 精修（Ah>0）的 AC 系数解码。寄存器驻留版与修正位读取。
using System.Runtime.CompilerServices;
using ImgCs.Core;
using ImgCs.Core.Huffman;

namespace ImgCs.Codecs.Jpeg;

internal static partial class JpegProgressiveDecoder
{
    /// <summary>
    /// 精修段寄存器驻留版（J-N6，2026-11-30，BL-114 形态移植到 progressive 独立路径）：
    /// 现实现每个符号/修正位都跨 ref-struct 调用边界（TryDecode/TryReadBit/ApplyCorrection 各 3-4 次
    /// 字段读写）。本版把 buffer/bitCount 提为局部全程驻留，快表与慢路径、修正位读取全部局部化，
    /// 位不足时才 Restore + EnsureBits + 重新导出（块内罕见路径）。位消费序列与现实现逐分支一致。
    /// </summary>
    internal static bool AcRefineInlineEnabled = true;

    private static bool DecodeAcRefineInline(
        ref EntropyBitReader reader,
        JpegHuffmanTable table,
        Span<int> block,
        int spectralStart,
        int spectralEnd,
        int approximationLow,
        ref int eobRun,
        out DecodeError error)
    {
        error = DecodeError.None;
        var delta = 1 << approximationLow;
        var k = spectralStart;
        var inheritedRun = eobRun > 0;
        var eobInThisBlock = false;

        var fast = table.FastTable;
        var bounds = table.BoundsTable;
        var values = table.ValuesTable;
        ref var fastRef = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(fast);
        ref var boundsRef = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(bounds);
        ref var valuesRef = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(values);
        ref var blockRef = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(block);

        ulong buffer = reader.Buffer;
        var bitCount = reader.BitCount;

        if (!inheritedRun)
        {
            while (k <= spectralEnd)
            {
                // 快表 9 位窥视（与 TryDecode 的 TryPeekBits 同口径：不足且补不上时 look=0 走慢路径）
                var look = 0;
                var peekOk = bitCount >= JpegHuffmanTable.FastBits;
                if (!peekOk)
                {
                    reader.Restore(buffer, bitCount);
                    peekOk = reader.EnsureBits(JpegHuffmanTable.FastBits);
                    buffer = reader.Buffer;
                    bitCount = reader.BitCount;
                }

                if (peekOk)
                {
                    look = (int)(buffer >> (64 - JpegHuffmanTable.FastBits));
                }

                // peek 失败（段尾/标记）时与现实现同路走慢路径（look=0 不进快表：fast[0] 通常非零）
                var entry = peekOk ? System.Runtime.CompilerServices.Unsafe.Add(ref fastRef, look) : 0;
                int symbol;
                int codeLen;
                if (entry != 0)
                {
                    symbol = entry >> 8;
                    codeLen = entry & 0xFF;
                }
                else
                {
                    // 慢路径：逐位复刻 TryDecodeSlow（从 length=1 起，位值从局部 buffer 顶部取；
                    // 段尾剩 <10 位时与现实现一样继续解短码，不提前失败）
                    var code = 0;
                    var matched = false;
                    symbol = 0;
                    codeLen = 0;
                    for (var len = 1; len <= 16; len++)
                    {
                        if (bitCount < len)
                        {
                            reader.Restore(buffer, bitCount);
                            if (!reader.EnsureBits(len))
                            {
                                buffer = reader.Buffer;
                                bitCount = reader.BitCount;
                                reader.Restore(buffer, bitCount);
                                error = DecodeError.Truncated;
                                return false;
                            }

                            buffer = reader.Buffer;
                            bitCount = reader.BitCount;
                        }

                        code = (code << 1) | (int)((buffer >> (64 - len)) & 1UL);
                        var max = System.Runtime.CompilerServices.Unsafe.Add(ref boundsRef, JpegHuffmanTable.BoundSlots + len);
                        if (max != JpegHuffmanTable.NoCode && code <= max)
                        {
                            var min = System.Runtime.CompilerServices.Unsafe.Add(ref boundsRef, len);
                            var pointer = System.Runtime.CompilerServices.Unsafe.Add(ref boundsRef, JpegHuffmanTable.BoundSlots * 2 + len);
                            var index = pointer + (code - min);
                            if ((uint)index >= (uint)values.Length)
                            {
                                reader.Restore(buffer, bitCount);
                                error = DecodeError.InvalidData;
                                return false;
                            }

                            symbol = System.Runtime.CompilerServices.Unsafe.Add(ref valuesRef, index);
                            codeLen = len;
                            matched = true;
                            break;
                        }
                    }

                    if (!matched)
                    {
                        reader.Restore(buffer, bitCount);
                        error = DecodeError.InvalidData;
                        return false;
                    }
                }

                buffer <<= codeLen;
                bitCount -= codeLen;

                var run = symbol >> 4;
                var size = symbol & 0x0F;

                if (size == 0)
                {
                    if (run < 15)
                    {
                        eobRun = (1 << run) - 1;
                        if (run > 0)
                        {
                            if (bitCount < run)
                            {
                                reader.Restore(buffer, bitCount);
                                if (!reader.EnsureBits(run))
                                {
                                    reader.Restore(reader.Buffer, reader.BitCount);
                                    error = DecodeError.Truncated;
                                    return false;
                                }

                                buffer = reader.Buffer;
                                bitCount = reader.BitCount;
                            }

                            var extra = (int)((buffer >> (64 - run)) & ((1UL << run) - 1));
                            buffer <<= run;
                            bitCount -= run;
                            eobRun += extra;
                        }

                        eobInThisBlock = true;
                        break;
                    }

                    // ZRL：跳过 16 个零历史系数，沿途非零历史系数读一个修正位
                    var zeroCount = 0;
                    while (k <= spectralEnd && zeroCount < 16)
                    {
                        var natural = ZigZag.ToNatural[k];
                        if (System.Runtime.CompilerServices.Unsafe.Add(ref blockRef, natural) != 0)
                        {
                            if (!ReadCorrectionBitInline(ref reader, ref buffer, ref bitCount, ref blockRef, natural, delta, out error))
                            {
                                return false;
                            }
                        }
                        else
                        {
                            zeroCount++;
                        }

                        k++;
                    }

                    continue;
                }

                // 新系数：先读符号位（1 正、0 负）
                if (bitCount < 1)
                {
                    reader.Restore(buffer, bitCount);
                    if (!reader.EnsureBits(1))
                    {
                        reader.Restore(reader.Buffer, reader.BitCount);
                        error = DecodeError.Truncated;
                        return false;
                    }

                    buffer = reader.Buffer;
                    bitCount = reader.BitCount;
                }

                var sign = (int)(buffer >> 63);
                buffer <<= 1;
                bitCount--;

                var remainingRun = run;
                while (k <= spectralEnd)
                {
                    var natural = ZigZag.ToNatural[k];
                    if (System.Runtime.CompilerServices.Unsafe.Add(ref blockRef, natural) != 0)
                    {
                        if (!ReadCorrectionBitInline(ref reader, ref buffer, ref bitCount, ref blockRef, natural, delta, out error))
                        {
                            return false;
                        }
                    }
                    else
                    {
                        if (remainingRun == 0)
                        {
                            System.Runtime.CompilerServices.Unsafe.Add(ref blockRef, natural) = sign != 0 ? delta : -delta;
                            k++;
                            break;
                        }

                        remainingRun--;
                    }

                    k++;
                }

                // 审计修复（2026-12-14）：游程越过谱尾且未落位时曾静默接受（与 Refine.cs 同口径）。
                if (remainingRun > 0)
                {
                    error = DecodeError.InvalidData;
                    return false;
                }
            }
        }

        if (inheritedRun || eobInThisBlock)
        {
            while (k <= spectralEnd)
            {
                var natural = ZigZag.ToNatural[k];
                if (System.Runtime.CompilerServices.Unsafe.Add(ref blockRef, natural) != 0)
                {
                    if (!ReadCorrectionBitInline(ref reader, ref buffer, ref bitCount, ref blockRef, natural, delta, out error))
                    {
                        return false;
                    }
                }

                k++;
            }

            if (ProfileScan)
            {
                RefineTailBlocks++;
            }

            if (inheritedRun) eobRun--;
        }

        reader.Restore(buffer, bitCount);
        return true;
    }

    /// <summary>修正位本地读取（J-N6）：位不足时走字段 refill，常规路径一次寄存器 peek + 移位。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool ReadCorrectionBitInline(
        ref EntropyBitReader reader,
        ref ulong buffer,
        ref int bitCount,
        ref int blockRef,
        int natural,
        int delta,
        out DecodeError error)
    {
        if (bitCount < 1)
        {
            reader.Restore(buffer, bitCount);
            if (!reader.EnsureBits(1))
            {
                reader.Restore(reader.Buffer, reader.BitCount);
                error = DecodeError.Truncated;
                return false;
            }

            buffer = reader.Buffer;
            bitCount = reader.BitCount;
        }

        var bit = (int)(buffer >> 63);
        buffer <<= 1;
        bitCount--;

        if (bit != 0)
        {
            ref var slot = ref System.Runtime.CompilerServices.Unsafe.Add(ref blockRef, natural);
            slot += slot >= 0 ? delta : -delta;
        }

        error = DecodeError.None;
        return true;
    }
}
