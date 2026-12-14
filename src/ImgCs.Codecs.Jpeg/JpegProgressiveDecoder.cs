// 渐进式 JPEG 解码（T-M1-08）。语义依据 T.81 G.1.2：
//   · 逐次逼近：先发高位（Al），精修扫描补 2^Al 位；EOBn 的运行长度含当前块（G.1.2.2 表 G.1）。
//   · 精修扫描的位序：Huffman 码 → 新系数符号位（1 正、0 负）→ 被跳过的非零历史系数的修正位。
// 系数缓冲为整图平面（ADR-JPEG-PROG 例外登记），全部扫描完成后逐 MCU 行反量化、IDCT 并写出。
// 按职责分片：本文件承载主流程与扫描编排；AC 首扫/精修的内联与回退版本、
// 重建段分别在 JpegProgressiveDecoder.AcFirst.cs / .AcRefine.cs / .Refine.cs / .Reconstruct.cs。
using System.Buffers;
using System.Diagnostics;
using ImgCs.Core;
using ImgCs.Core.Huffman;

namespace ImgCs.Codecs.Jpeg;

internal static partial class JpegProgressiveDecoder
{
    /// <summary>ADR-JPEG-PROG 登记的系数缓冲上限：256 MB。</summary>
    private const long CoefficientLimitBytes = 256L * 1024 * 1024;

    /// <summary>
    /// 系数平面池（T-F03）：共享 <see cref="ArrayPool{T}"/> 的最大桶是 1 M 元素（4 MB），
    /// 1080p 4:2:0 的 Y 平面 2.07 M 元素每轮都新分配并丢弃。自定义池扩到 4 M 元素（16 MB）、
    /// 每桶 4 块，跨调用复用；超过上限的请求由池内直接分配，语义与共享池一致。
    /// </summary>
    private static readonly ArrayPool<int> CoefficientPool = ArrayPool<int>.Create(
        maxArrayLength: 4 * 1024 * 1024,
        maxArraysPerBucket: 4);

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

    public static bool TryDecode(JpegFile file, ReadOnlySpan<byte> data, Span<byte> destination, int stride, out DecodeError error, CancellationToken cancellationToken = default, int bytesPerPixel = 4)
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
                // P4-6：渐进路径持有独立整图系数数组，平面不再自带系数槽。
                planes[c] = new ComponentPlane(component, blocksWide, component.VerticalSampling * 8, allocateCoefficients: false);
                coefficients[c] = CoefficientPool.Rent(blocksWide * blocksHigh * 64);
                rented.Add(coefficients[c]);
                Array.Clear(coefficients[c], 0, blocksWide * blocksHigh * 64);
            }

            foreach (var scan in file.Scans)
            {
                if (!DecodeScan(frame, scan, data, coefficients, out error)) return false;
            }

            var writer = new JpegRowWriter(frame, planes, bytesPerPixel);
            var scratch = new int[512];

            // 自然序量化表：每分量一次预排，供末遍重建的向量反量化（系数按 natural 序存储，
            // 量化表按 zigzag 序存储，预排后两者同序可 8 系数一批向量乘；整数乘法精确，产物不变）
            // 审计修复（2026-12-14）：取各分量最后一次出现扫描的量化表快照，而不是文件最终表。
            // 渐进式允许扫描间重定义 DQT，用最终表会把旧扫描系数按新表反量化。
            var quantSnapshot = new JpegQuantTable?[frame.ComponentCount];
            foreach (var scan in file.Scans)
            {
                for (var i = 0; i < scan.ComponentCount; i++)
                {
                    var sc = scan.Components[i];
                    if (sc.ComponentIndex >= 0 && sc.ComponentIndex < quantSnapshot.Length)
                    {
                        quantSnapshot[sc.ComponentIndex] = scan.QuantTables[sc.ComponentQuantTableId];
                    }
                }
            }

            var quantNatural = new int[frame.ComponentCount][];
            for (var c = 0; c < frame.ComponentCount; c++)
            {
                var natural = new int[64];
                var quant = quantSnapshot[c] ?? file.QuantTables[frame.Components[c].QuantTableId];
                for (var zigzag = 0; zigzag < 64; zigzag++) natural[ZigZag.ToNatural[zigzag]] = quant.Values[zigzag];
                quantNatural[c] = natural;
            }

            var reconstructStart = ProfileScan ? Stopwatch.GetTimestamp() : 0L;
            for (var mcuRow = 0; mcuRow < frame.McuRows; mcuRow++)
            {
                // 取消（ADR-035，IR-21）：重构阶段按 MCU 行检查。
                if (cancellationToken.IsCancellationRequested)
                {
                    error = DecodeError.Cancelled;
                    return false;
                }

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
            foreach (var buffer in rented) CoefficientPool.Return(buffer);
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
}
