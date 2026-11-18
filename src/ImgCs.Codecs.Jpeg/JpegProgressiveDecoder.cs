// 渐进式 JPEG 解码（T-M1-08）。语义依据 T.81 G.1.2：
//   · 逐次逼近：先发高位（Al），精修扫描补 2^Al 位；EOBn 的运行长度含当前块（G.1.2.2 表 G.1）。
//   · 精修扫描的位序：Huffman 码 → 新系数符号位（1 正、0 负）→ 被跳过的非零历史系数的修正位。
// 系数缓冲为整图平面（ADR-JPEG-PROG 例外登记），全部扫描完成后逐 MCU 行反量化、IDCT 并写出。
using System.Buffers;
using ImgCs.Codecs.Jpeg.Kernels;
using ImgCs.Core;
using ImgCs.Core.Huffman;

namespace ImgCs.Codecs.Jpeg;

internal static class JpegProgressiveDecoder
{
    internal static bool CaptureCoefficients;
    internal static int TraceScan = -1;
    internal static int TraceBlock = -1;
    internal static readonly List<string> Trace = [];
    internal static int CurrentScan;
    internal static bool VariantD;

    internal static int[][]? CapturedPlanes;


    /// <summary>ADR-JPEG-PROG 登记的系数缓冲上限：256 MB。</summary>
    private const long CoefficientLimitBytes = 256L * 1024 * 1024;

    public static bool TryDecode(JpegFile file, ReadOnlySpan<byte> data, Span<byte> destination, int stride, out DecodeError error)
    {
        error = DecodeError.None;
        var frame = file.Frame;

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
            for (var mcuRow = 0; mcuRow < frame.McuRows; mcuRow++)
            {
                ReconstructMcuRow(file, planes, coefficients, mcuRow, scratch);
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

            if (CaptureCoefficients)
            {
                CapturedPlanes = new int[coefficients.Length][];
                for (var c = 0; c < coefficients.Length; c++)
                {
                    var count = frame.McuColumns * frame.Components[c].HorizontalSampling *
                                frame.McuRows * frame.Components[c].VerticalSampling * 64;
                    var copy = new int[count];
                    Array.Copy(coefficients[c], copy, count);
                    CapturedPlanes[c] = copy;
                }
            }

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
            ? DecodeAcFirst(ref reader, acTable, block, scan.SpectralStart, scan.SpectralEnd, scan.ApproxLow, ref eobRun, out error)
            : DecodeAcRefine(ref reader, acTable, block, scan.SpectralStart, scan.SpectralEnd, scan.ApproxLow, ref eobRun, out error);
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

        var k = spectralStart;
        while (k <= spectralEnd)
        {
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

        if (eobRun > 0)
        {
            while (k <= spectralEnd)
            {
                var natural = ZigZag.ToNatural[k];
                if (block[natural] != 0)
                {
                    if (!ApplyCorrection(ref reader, block, natural, delta)) { error = DecodeError.Truncated; return false; }
                }

                k++;
            }

            // 当前块计入本次运行；只有继承的运行才需要在进入时消耗计数。
            if (inheritedRun) eobRun--;
        }

        return true;
    }

    private static bool ApplyCorrection(ref EntropyBitReader reader, Span<int> block, int natural, int delta)
    {
        if (!reader.TryReadBit(out var bit)) return false;
        if (bit != 0) block[natural] += block[natural] >= 0 ? delta : -delta;
        return true;
    }

    private static int Extend(int bits, int size)
    {
        var threshold = 1 << (size - 1);
        return bits >= threshold ? bits : bits - (1 << size) + 1;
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

    private static void ReconstructMcuRow(JpegFile file, ComponentPlane[] planes, int[][] coefficients, int mcuRow, int[] scratch)
    {
        var frame = file.Frame;

        for (var c = 0; c < planes.Length; c++)
        {
            var component = frame.Components[c];
            var plane = planes[c];
            var source = coefficients[c];
            var quant = file.QuantTables[component.QuantTableId];
            var blocksWide = plane.BlocksWide;
            var strip = plane.Slot(mcuRow);

            for (var by = 0; by < component.VerticalSampling; by++)
            {
                var destinationOffset = by * 8 * plane.StripStride;
                for (var bx = 0; bx < blocksWide; bx++)
                {
                    var blockIndex = (mcuRow * component.VerticalSampling + by) * blocksWide + bx;
                    var block = source.AsSpan(blockIndex * 64, 64);
                    Dequantize(block, quant, scratch.AsSpan(64, 64));
                    Idct.Transform(scratch.AsSpan(64, 64), scratch.AsSpan(0, 64), strip, destinationOffset + bx * 8, plane.StripStride);
                }
            }
        }
    }

    private static void Dequantize(ReadOnlySpan<int> coefficients, JpegQuantTable quant, Span<int> destination)
    {
        for (var zigzag = 0; zigzag < 64; zigzag++)
        {
            var natural = ZigZag.ToNatural[zigzag];
            destination[natural] = coefficients[natural] * quant.Values[zigzag];
        }
    }
}
