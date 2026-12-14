// 渐进式 JPEG AC 系数的非内联回退实现：首扫与精修各一份，供沙盒对照与缺 SIMD 环境的路径。
using System.Runtime.CompilerServices;
using ImgCs.Core;
using ImgCs.Core.Huffman;

namespace ImgCs.Codecs.Jpeg;

internal static partial class JpegProgressiveDecoder
{
    /// <summary>AC 首扫（G.1.2.2）：EOBn 运行长度含当前块，剩余块数 = 运行长度 - 1。</summary>
    private static bool DecodeAcFirst(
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

        // 首扫段双符号预解（BL-126）：一次宽 peek 解两个码字与第一个幅度位，第二符号幅度位
        // 由 pending 状态按序读。s2 越段尾（块尾自然结束，位流紧接下一块）或 ZRL/EOB 时
        // TryDecodeTwoFirstScan 返回 0 且不消费，安全回退下面的单符号路径。
        var k = spectralStart;
        var pendingSymbol = 0;
        var hasPending = false;
        while (k <= spectralEnd || hasPending)
        {
            if (hasPending)
            {
                var pendingSize = pendingSymbol & 0x0F;
                if (!reader.TryReadBits(pendingSize, out var pendingBits)) { error = DecodeError.Truncated; return false; }
                k += pendingSymbol >> 4;
                if (k > spectralEnd) { error = DecodeError.InvalidData; return false; }
                block[ZigZag.ToNatural[k]] = Extend(pendingBits, pendingSize) * (1 << approximationLow);
                k++;
                hasPending = false;
                continue;
            }

            var decoded = table.TryDecodeTwoFirstScan(ref reader, k, spectralEnd, out var symbol1, out var amplitude1, out var symbol2);
            if (decoded == 2)
            {
                k += symbol1 >> 4;
                if (k > spectralEnd) { error = DecodeError.InvalidData; return false; }
                block[ZigZag.ToNatural[k]] = Extend(amplitude1, symbol1 & 0x0F) * (1 << approximationLow);
                k++;
                pendingSymbol = symbol2;
                hasPending = true;
                continue;
            }

            if (!table.TryDecode(ref reader, out var symbol)) { error = DecodeError.InvalidData; return false; }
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
                    if (!reader.TryReadBits(run, out var extra)) { error = DecodeError.Truncated; return false; }
                    eobRun += extra;
                }

                return true;
            }

            k += run;
            if (k > spectralEnd) { error = DecodeError.InvalidData; return false; }
            if (!reader.TryReadBits(size, out var bits)) { error = DecodeError.Truncated; return false; }

            block[ZigZag.ToNatural[k]] = Extend(bits, size) * (1 << approximationLow);
            k++;
        }

        return true;
    }

    /// <summary>AC 精修扫描（G.1.2.3）：码 → 新系数符号位 → 跳过的非零历史系数的修正位。</summary>
    private static bool DecodeAcRefine(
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

        if (!inheritedRun)
        {
            while (k <= spectralEnd)
            {
                if (!table.TryDecode(ref reader, out var symbol)) { error = DecodeError.InvalidData; return false; }
                var run = symbol >> 4;
                var size = symbol & 0x0F;

                if (size == 0)
                {
                    if (run < 15)
                    {
                        eobRun = (1 << run) - 1;
                        if (run > 0)
                        {
                            if (!reader.TryReadBits(run, out var extra)) { error = DecodeError.Truncated; return false; }
                            eobRun += extra;
                        }

                        // EOB0 时 eobRun 为 0，但本块剩余非零系数的修正位仍必须读（否则位流失步）
                        eobInThisBlock = true;
                        break;
                    }

                    // ZRL：跳过 16 个零历史系数，沿途非零历史系数读一个修正位。
                    var zeroCount = 0;
                    while (k <= spectralEnd && zeroCount < 16)
                    {
                        var natural = ZigZag.ToNatural[k];
                        if (block[natural] != 0)
                        {
                            if (!ApplyCorrection(ref reader, block, natural, delta)) { error = DecodeError.Truncated; return false; }
                        }
                        else
                        {
                            zeroCount++;
                        }

                        k++;
                    }

                    continue;
                }

                // 新系数：先读符号位（1 正、0 负）。
                if (!reader.TryReadBit(out var sign)) { error = DecodeError.Truncated; return false; }

                var remainingRun = run;
                while (k <= spectralEnd)
                {
                    var natural = ZigZag.ToNatural[k];
                    if (block[natural] != 0)
                    {
                        if (!ApplyCorrection(ref reader, block, natural, delta)) { error = DecodeError.Truncated; return false; }
                    }
                    else
                    {
                        if (remainingRun == 0)
                        {
                            block[natural] = sign != 0 ? delta : -delta;
                            k++;
                            break;
                        }

                        remainingRun--;
                    }

                    k++;
                }

                // 审计修复（2026-12-14）：游程越过谱尾且未落位时曾静默接受，位流失步后不报错。
                if (remainingRun > 0)
                {
                    error = DecodeError.InvalidData;
                    return false;
                }

            }
        }

        if (inheritedRun || eobInThisBlock)
        {
            var tailCorrections = 0;
            while (k <= spectralEnd)
            {
                var natural = ZigZag.ToNatural[k];
                if (block[natural] != 0)
                {
                    if (!ApplyCorrection(ref reader, block, natural, delta)) { error = DecodeError.Truncated; return false; }
                    tailCorrections++;
                }

                k++;
            }

            if (ProfileScan)
            {
                RefineTailBlocks++;
                RefineTailCorrections += tailCorrections;
            }

            // 当前块计入本次运行；只有继承的运行才需要在进入时消耗计数。
            if (inheritedRun) eobRun--;
        }

        return true;
    }

    /// <summary>
    /// 修正位应用：读 1 位，非零则按当前符号方向加减 delta。
    /// AggressiveInlining（2026-11-29 汇编级简化）：JitDisasm 显示精修段每次修正一次 call。
    /// natural ∈ [0,63]（block 每块 64 项），索引走 Unsafe.Add 消 bounds check。
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool ApplyCorrection(ref EntropyBitReader reader, Span<int> block, int natural, int delta)
    {
        if (!reader.TryReadBit(out var bit)) return false;
        if (bit != 0)
        {
            ref var blockRef = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(block);
            ref var slot = ref System.Runtime.CompilerServices.Unsafe.Add(ref blockRef, natural);
            slot += slot >= 0 ? delta : -delta;
        }

        return true;
    }
}
