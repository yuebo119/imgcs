// 渐进式 JPEG 解码（T-M1-08）。语义依据 T.81 G.1.2：
//   · 逐次逼近：先发高位（Al），精修扫描补 2^Al 位；EOBn 的运行长度含当前块（G.1.2.2 表 G.1）。
//   · 精修扫描的位序：Huffman 码 → 新系数符号位（1 正、0 负）→ 被跳过的非零历史系数的修正位。
// 系数缓冲为整图平面（ADR-JPEG-PROG 例外登记），全部扫描完成后逐 MCU 行反量化、IDCT 并写出。
using System.Buffers;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using ImgCs.Codecs.Jpeg.Kernels;
using ImgCs.Core;
using ImgCs.Core.Huffman;

namespace ImgCs.Codecs.Jpeg;

internal static class JpegProgressiveDecoder
{
    /// <summary>ADR-JPEG-PROG 登记的系数缓冲上限：256 MB。</summary>
    private const long CoefficientLimitBytes = 256L * 1024 * 1024;

    /// <summary>诊断：是否记录各扫描段耗时（供渐进式段归因）。</summary>
    internal static bool ProfileScan;

    /// <summary>诊断：首扫（Ah=0）累计耗时（ms），仅 <see cref="ProfileScan"/> 为 true 时记录。</summary>
    internal static double FirstScanMs;

    /// <summary>诊断：精修扫描（Ah&gt;0）累计耗时（ms），仅 <see cref="ProfileScan"/> 为 true 时记录。</summary>
    internal static double RefineScanMs;

    /// <summary>诊断：精修段继承 eobRun 尾部路径统计（仅 <see cref="ProfileScan"/> 下累计，供修正位批量候选取证）。</summary>
    internal static long RefineTailBlocks;
    internal static long RefineTailCorrections;

    /// <summary>诊断：末遍重建（反量化 + IDCT + 写出）耗时（ms），仅 <see cref="ProfileScan"/> 为 true 时记录。</summary>
    internal static double ReconstructMs;

    public static bool TryDecode(JpegFile file, ReadOnlySpan<byte> data, Span<byte> destination, int stride, out DecodeError error)
    {
        error = DecodeError.None;
        var frame = file.Frame;

        if (ProfileScan)
        {
            FirstScanMs = 0;
            RefineScanMs = 0;
            ReconstructMs = 0;
            RefineTailBlocks = 0;
            RefineTailCorrections = 0;
        }

        if (!JpegBaselineDecoder.ValidateSampling(frame, out error)) return false;

        foreach (var scan in file.Scans)
        {
            if (!JpegBaselineDecoder.ValidateTables(scan, out error)) return false;
        }

        long totalCoefficientBytes = 0;
        for (var c = 0; c < frame.ComponentCount; c++)
        {
            totalCoefficientBytes += (long)frame.McuColumns * frame.Components[c].HorizontalSampling *
                                      frame.McuRows * frame.Components[c].VerticalSampling * 64 * sizeof(int);
        }

        if (totalCoefficientBytes > CoefficientLimitBytes)
        {
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        var planes = new ComponentPlane[frame.ComponentCount];
        var coefficients = new int[frame.ComponentCount][];
        var rented = new List<int[]>();

        try
        {
            for (var c = 0; c < frame.ComponentCount; c++)
            {
                var component = frame.Components[c];
                var blocksWide = frame.McuColumns * component.HorizontalSampling;
                var blocksHigh = frame.McuRows * component.VerticalSampling;
                planes[c] = new ComponentPlane(component, blocksWide, component.VerticalSampling * 8);
                coefficients[c] = ArrayPool<int>.Shared.Rent(blocksWide * blocksHigh * 64);
                rented.Add(coefficients[c]);
                Array.Clear(coefficients[c], 0, blocksWide * blocksHigh * 64);
            }

            foreach (var scan in file.Scans)
            {
                if (!DecodeScan(frame, scan, data, coefficients, out error)) return false;
            }

            var writer = new JpegRowWriter(frame, planes);
            var scratch = new int[512];

            // 自然序量化表：每分量一次预排，供末遍重建的向量反量化（系数按 natural 序存储，
            // 量化表按 zigzag 序存储，预排后两者同序可 8 系数一批向量乘；整数乘法精确，产物不变）
            var quantNatural = new int[frame.ComponentCount][];
            for (var c = 0; c < frame.ComponentCount; c++)
            {
                var natural = new int[64];
                var quant = file.QuantTables[frame.Components[c].QuantTableId];
                for (var zigzag = 0; zigzag < 64; zigzag++) natural[ZigZag.ToNatural[zigzag]] = quant.Values[zigzag];
                quantNatural[c] = natural;
            }

            var reconstructStart = ProfileScan ? Stopwatch.GetTimestamp() : 0L;
            for (var mcuRow = 0; mcuRow < frame.McuRows; mcuRow++)
            {
                ReconstructMcuRow(file, planes, coefficients, quantNatural, mcuRow, scratch);
                if (mcuRow >= 1)
                {
                    writer.WriteRows(mcuRow - 1, destination, stride);
                    writer.SaveLastRow(mcuRow - 1);
                }
            }

            if (frame.McuRows >= 1)
            {
                writer.WriteRows(frame.McuRows - 1, destination, stride);
            }

            if (ProfileScan) ReconstructMs = (Stopwatch.GetTimestamp() - reconstructStart) * 1000.0 / Stopwatch.Frequency;
            return true;
        }
        finally
        {
            foreach (var plane in planes) plane?.Dispose();
            foreach (var buffer in rented) ArrayPool<int>.Shared.Return(buffer);
        }
    }

    private static bool DecodeScan(JpegFrame frame, JpegScan scan, ReadOnlySpan<byte> data, int[][] coefficients, out DecodeError error)
    {
        error = DecodeError.None;
        var entropy = data[scan.EntropyStart..scan.EntropyEnd];
        var reader = new EntropyBitReader(entropy);
        var dcPredictors = new int[frame.ComponentCount];
        var eobRun = 0;
        var mcuIndex = 0;
        var interleaved = scan.ComponentCount > 1;
        var scanStart = ProfileScan ? Stopwatch.GetTimestamp() : 0L;

        var unitColumns = interleaved ? frame.McuColumns : ActualBlocksWide(frame, scan.Components[0].ComponentIndex);
        var unitRows = interleaved ? frame.McuRows : ActualBlocksHigh(frame, scan.Components[0].ComponentIndex);

        for (var unitRow = 0; unitRow < unitRows; unitRow++)
        {
            for (var unitX = 0; unitX < unitColumns; unitX++)
            {
                if (scan.RestartInterval > 0 && mcuIndex > 0 && mcuIndex % scan.RestartInterval == 0)
                {
                    if (!Restart(ref reader, ref entropy, dcPredictors, ref eobRun, out error)) return false;
                }

                if (interleaved)
                {
                    for (var i = 0; i < scan.ComponentCount; i++)
                    {
                        var scanComponent = scan.Components[i];
                        var componentIndex = scanComponent.ComponentIndex;
                        var component = frame.Components[componentIndex];
                        var blocksWide = frame.McuColumns * component.HorizontalSampling;
                        var plane = coefficients[componentIndex];

                        for (var by = 0; by < component.VerticalSampling; by++)
                        {
                            for (var bx = 0; bx < component.HorizontalSampling; bx++)
                            {
                                var blockIndex = (unitRow * component.VerticalSampling + by) * blocksWide + unitX * component.HorizontalSampling + bx;
                                var block = plane.AsSpan(blockIndex * 64, 64);
                                if (!DecodeBlock(scan, ref reader, scanComponent, block, ref dcPredictors[componentIndex], ref eobRun, out error)) return false;
                            }
                        }
                    }
                }
                else
                {
                    var scanComponent = scan.Components[0];
                    var componentIndex = scanComponent.ComponentIndex;
                    var component = frame.Components[componentIndex];
                    var blocksWide = frame.McuColumns * component.HorizontalSampling;
                    var block = coefficients[componentIndex].AsSpan((unitRow * blocksWide + unitX) * 64, 64);
                    if (!DecodeBlock(scan, ref reader, scanComponent, block, ref dcPredictors[componentIndex], ref eobRun, out error)) return false;
                }

                mcuIndex++;
            }
        }

        if (ProfileScan)
        {
            var elapsed = (Stopwatch.GetTimestamp() - scanStart) * 1000.0 / Stopwatch.Frequency;
            if (scan.ApproxHigh == 0) FirstScanMs += elapsed; else RefineScanMs += elapsed;
        }

        return true;
    }

    private static int ActualBlocksWide(JpegFrame frame, int componentIndex)
    {
        var component = frame.Components[componentIndex];
        return (frame.Width * component.HorizontalSampling + 8 * frame.MaxHorizontalSampling - 1) / (8 * frame.MaxHorizontalSampling);
    }

    private static int ActualBlocksHigh(JpegFrame frame, int componentIndex)
    {
        var component = frame.Components[componentIndex];
        return (frame.Height * component.VerticalSampling + 8 * frame.MaxVerticalSampling - 1) / (8 * frame.MaxVerticalSampling);
    }

    private static bool DecodeBlock(
        JpegScan scan,
        ref EntropyBitReader reader,
        in JpegScanComponent scanComponent,
        Span<int> block,
        ref int dcPredictor,
        ref int eobRun,
        out DecodeError error)
    {
        error = DecodeError.None;

        if (scan.SpectralStart == 0)
        {
            if (scan.ApproxHigh == 0)
            {
                var dcTable = scan.DcTables[scanComponent.DcTableId];
                if (dcTable is null) { error = DecodeError.InvalidData; return false; }
                if (!dcTable.TryDecode(ref reader, out var symbol) || symbol > 11) { error = DecodeError.InvalidData; return false; }

                if (symbol > 0)
                {
                    if (!reader.TryReadBits(symbol, out var bits)) { error = DecodeError.Truncated; return false; }
                    dcPredictor += Extend(bits, symbol);
                }

                block[0] = dcPredictor << scan.ApproxLow;
            }
            else
            {
                if (!reader.TryReadBit(out var bit)) { error = DecodeError.Truncated; return false; }
                if (bit != 0)
                {
                    var delta = 1 << scan.ApproxLow;
                    block[0] += block[0] >= 0 ? delta : -delta;
                }
            }
        }

        if (scan.SpectralEnd == 0) return true;

        var acTable = scan.AcTables[scanComponent.AcTableId];
        if (acTable is null) { error = DecodeError.InvalidData; return false; }

        return scan.ApproxHigh == 0
            ? (AcFirstInlineEnabled
                ? DecodeAcFirstInline(ref reader, acTable, block, scan.SpectralStart, scan.SpectralEnd, scan.ApproxLow, ref eobRun, out error)
                : DecodeAcFirst(ref reader, acTable, block, scan.SpectralStart, scan.SpectralEnd, scan.ApproxLow, ref eobRun, out error))
            : (AcRefineInlineEnabled
                ? DecodeAcRefineInline(ref reader, acTable, block, scan.SpectralStart, scan.SpectralEnd, scan.ApproxLow, ref eobRun, out error)
                : DecodeAcRefine(ref reader, acTable, block, scan.SpectralStart, scan.SpectralEnd, scan.ApproxLow, ref eobRun, out error));
    }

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

    /// <summary>
    /// 精修段寄存器驻留版（J-N6，2026-11-30，BL-114 形态移植到 progressive 独立路径）：
    /// 现实现每个符号/修正位都跨 ref-struct 调用边界（TryDecode/TryReadBit/ApplyCorrection 各 3-4 次
    /// 字段读写）。本版把 buffer/bitCount 提为局部全程驻留，快表与慢路径、修正位读取全部局部化，
    /// 位不足时才 Restore + EnsureBits + 重新导出（块内罕见路径）。位消费序列与现实现逐分支一致。
    /// </summary>
    /// <summary>精修段寄存器驻留版开关（J-N6）：默认 true，沙盒 progressive-refine-ab 全语料 8-11.5% 收益。</summary>
    internal static bool AcRefineInlineEnabled = true;

    /// <summary>首扫段寄存器驻留版开关（J-N7）：默认 true，隔离收益由沙盒分离测量。</summary>
    internal static bool AcFirstInlineEnabled = true;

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

    private static int Extend(int bits, int size)
    {
        // 无分支符号扩展（同 JpegDecoder.Extend，BL-116）：progressive 的 Extend 调用稀疏（eobRun 跳块），
        // 收益近中性，但保持两份实现一致、无害。
        var s = bits >> (size - 1);
        return bits - ((s - 1) & ((1 << size) - 1));
    }

    private static bool Restart(ref EntropyBitReader reader, ref ReadOnlySpan<byte> entropy, int[] dcPredictors, ref int eobRun, out DecodeError error)
    {
        error = DecodeError.None;
        var position = reader.AlignToByteAndGetPosition();

        if (position + 1 >= entropy.Length || entropy[position] != 0xFF ||
            entropy[position + 1] is < 0xD0 or > 0xD7)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        Array.Clear(dcPredictors);
        eobRun = 0;
        entropy = entropy[(position + 2)..];
        reader = new EntropyBitReader(entropy);
        return true;
    }

    private static void ReconstructMcuRow(JpegFile file, ComponentPlane[] planes, int[][] coefficients, int[][] quantNatural, int mcuRow, int[] scratch)
    {
        var frame = file.Frame;

        for (var c = 0; c < planes.Length; c++)
        {
            var component = frame.Components[c];
            var plane = planes[c];
            var source = coefficients[c];
            var quantNat = quantNatural[c];
            var blocksWide = plane.BlocksWide;
            var strip = plane.Slot(mcuRow);

            for (var by = 0; by < component.VerticalSampling; by++)
            {
                var destinationOffset = by * 8 * plane.StripStride;
                for (var bx = 0; bx < blocksWide; bx++)
                {
                    var blockIndex = (mcuRow * component.VerticalSampling + by) * blocksWide + bx;
                    var block = source.AsSpan(blockIndex * 64, 64);
                    var destination = destinationOffset + bx * 8;
                    // 与基线路径同源：AVX2 下走 8 列并行版（与 FastIdct 逐字节一致），否则回退矩阵法。
                    // JP-N1（2026-11-30）：AVX2 路径把反量化融合进 IDCT 入口，省掉每块 256 B 的
                    // scratch 中转（Dequantize 8 次 store + Transform 8 次 load）；沙盒
                    // jpeg-dequant-fuse-ab 16384 块 B/A 0.906-0.911，产物逐字节一致。
                    if (IdctVector.IsSupported)
                    {
                        IdctVector.TransformDequant(block, quantNat, strip, destination, plane.StripStride);
                    }
                    else
                    {
                        var dequantized = scratch.AsSpan(64, 64);
                        Dequantize(block, quantNat, dequantized);
                        Idct.Transform(dequantized, scratch.AsSpan(0, 64), strip, destination, plane.StripStride);
                    }
                }
            }
        }
    }

    /// <summary>
    /// 反量化：系数与量化表均按 natural 序。AVX2 可用时 8 系数一批向量乘（沙盒 5.0–5.6×，逐值一致），
    /// 否则退化为标量直乘（自然序，无 ZigZag 查表）。
    /// </summary>
    private static void Dequantize(ReadOnlySpan<int> coefficients, ReadOnlySpan<int> quantNatural, Span<int> destination)
    {
        if (Vector256.IsHardwareAccelerated)
        {
            ref var c0 = ref MemoryMarshal.GetReference(coefficients);
            ref var q0 = ref MemoryMarshal.GetReference(quantNatural);
            ref var d0 = ref MemoryMarshal.GetReference(destination);
            for (var i = 0; i < 64; i += 8)
            {
                var c = Vector256.LoadUnsafe(ref c0, (nuint)i);
                var q = Vector256.LoadUnsafe(ref q0, (nuint)i);
                (c * q).StoreUnsafe(ref d0, (nuint)i);
            }
        }
        else
        {
            for (var i = 0; i < 64; i++)
            {
                destination[i] = coefficients[i] * quantNatural[i];
            }
        }
    }
}
