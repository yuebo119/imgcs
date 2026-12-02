// 渐进式 JPEG 首扫（Ah=0）的 AC 系数解码。寄存器驻留版与开关。
using ImgCs.Core;
using ImgCs.Core.Huffman;

namespace ImgCs.Codecs.Jpeg;

internal static partial class JpegProgressiveDecoder
{
    /// <summary>
    /// 首扫段寄存器驻留版（J-N7，2026-11-30）：把 DecodeAcFirst 的位操作全部局部化——
    /// TryDecodeTwoFirstScan（双符号预解）的两次宽 peek 与 Consume、单符号回退的快表/慢路径、
    /// pending 幅度位读取，buffer/bitCount 全程驻留寄存器，位不足才走字段 refill。
    /// 位消费序列与现实现逐分支一致（含 peek 失败 look=0 不回快表的语义）。
    /// </summary>
    private static bool DecodeAcFirstInline(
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

        if (eobRun > 0)
        {
            eobRun--;
            return true;
        }

        var fast = table.FastTable;
        ref var fastRef = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(fast);
        ref var blockRef = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(block);

        ulong buffer = reader.Buffer;
        var bitCount = reader.BitCount;
        var magnitude = 1 << approximationLow;
        var k = spectralStart;
        var pendingSymbol = 0;
        var hasPending = false;

        while (k <= spectralEnd || hasPending)
        {
            if (hasPending)
            {
                var pendingSize = pendingSymbol & 0x0F;
                if (bitCount < pendingSize)
                {
                    reader.Restore(buffer, bitCount);
                    if (!reader.EnsureBits(pendingSize))
                    {
                        reader.Restore(reader.Buffer, reader.BitCount);
                        error = DecodeError.Truncated;
                        return false;
                    }

                    buffer = reader.Buffer;
                    bitCount = reader.BitCount;
                }

                var pendingBits = (int)((buffer >> (64 - pendingSize)) & ((1UL << pendingSize) - 1));
                buffer <<= pendingSize;
                bitCount -= pendingSize;
                k += pendingSymbol >> 4;
                if (k > spectralEnd) { error = DecodeError.InvalidData; return false; }
                System.Runtime.CompilerServices.Unsafe.Add(ref blockRef, ZigZag.ToNatural[k]) = Extend(pendingBits, pendingSize) * magnitude;
                k++;
                hasPending = false;
                continue;
            }

            // 双符号预解内联（TryDecodeTwoFirstScan）：两次 peek 均不消费，成功后一次 Consume
            var twoDecoded = false;
            var look1Ok = bitCount >= JpegHuffmanTable.FastBits;
            if (!look1Ok)
            {
                reader.Restore(buffer, bitCount);
                look1Ok = reader.EnsureBits(JpegHuffmanTable.FastBits);
                buffer = reader.Buffer;
                bitCount = reader.BitCount;
            }

            if (look1Ok)
            {
                var look1 = (int)(buffer >> (64 - JpegHuffmanTable.FastBits));
                var e1 = System.Runtime.CompilerServices.Unsafe.Add(ref fastRef, look1);
                if (e1 != 0)
                {
                    var len1 = e1 & 0xFF;
                    var sym1 = e1 >> 8;
                    var size1 = sym1 & 0x0F;
                    if (size1 != 0)
                    {
                        var wideNeed = len1 + size1 + JpegHuffmanTable.FastBits;
                        var wideOk = bitCount >= wideNeed;
                        if (!wideOk)
                        {
                            reader.Restore(buffer, bitCount);
                            wideOk = reader.EnsureBits(wideNeed);
                            buffer = reader.Buffer;
                            bitCount = reader.BitCount;
                        }

                        if (wideOk)
                        {
                            var wide = (int)(buffer >> (64 - wideNeed));
                            var e2 = System.Runtime.CompilerServices.Unsafe.Add(ref fastRef, wide & 0x1FF);
                            if (e2 != 0)
                            {
                                var sym2 = e2 >> 8;
                                if ((sym2 & 0x0F) != 0)
                                {
                                    var secondPosition = k + (sym1 >> 4) + 1 + (sym2 >> 4);
                                    if (secondPosition <= spectralEnd)
                                    {
                                        var amplitude1 = (wide >> JpegHuffmanTable.FastBits) & ((1 << size1) - 1);
                                        var total = len1 + size1 + (e2 & 0xFF);
                                        buffer <<= total;
                                        bitCount -= total;
                                        k += sym1 >> 4;
                                        if (k > spectralEnd) { error = DecodeError.InvalidData; return false; }
                                        System.Runtime.CompilerServices.Unsafe.Add(ref blockRef, ZigZag.ToNatural[k]) = Extend(amplitude1, size1) * magnitude;
                                        k++;
                                        pendingSymbol = sym2;
                                        hasPending = true;
                                        twoDecoded = true;
                                    }
                                }
                            }
                        }
                    }
                }
            }

            if (twoDecoded) continue;

            // 单符号回退（TryDecode + TryReadBits 局部化，快表/慢路径同 J-N6 形态）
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
                // 慢路径逐位复刻 TryDecodeSlow（与 J-N6 同型，段尾行为与现实现一致）
                var bounds = table.BoundsTable;
                var values = table.ValuesTable;
                ref var boundsRef = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(bounds);
                ref var valuesRef = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(values);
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
                if (run == 15)
                {
                    k += 16;
                    continue;
                }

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

                reader.Restore(buffer, bitCount);
                return true;
            }

            k += run;
            if (k > spectralEnd) { error = DecodeError.InvalidData; return false; }
            if (bitCount < size)
            {
                reader.Restore(buffer, bitCount);
                if (!reader.EnsureBits(size))
                {
                    reader.Restore(reader.Buffer, reader.BitCount);
                    error = DecodeError.Truncated;
                    return false;
                }

                buffer = reader.Buffer;
                bitCount = reader.BitCount;
            }

            var bits = (int)((buffer >> (64 - size)) & ((1UL << size) - 1));
            buffer <<= size;
            bitCount -= size;
            System.Runtime.CompilerServices.Unsafe.Add(ref blockRef, ZigZag.ToNatural[k]) = Extend(bits, size) * magnitude;
            k++;
        }

        reader.Restore(buffer, bitCount);
        return true;
    }

    /// <summary>首扫段寄存器驻留版开关（J-N7）：默认 true，隔离收益由沙盒分离测量。</summary>
    internal static bool AcFirstInlineEnabled = true;
}
