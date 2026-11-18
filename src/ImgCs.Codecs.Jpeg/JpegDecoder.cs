// JPEG 解码入口（T-M1-07 基线，T-M1-08 渐进式）。解析（JpegParser）→ 熵解码 → 反量化与 IDCT → 上采样与色彩。
using System.Buffers;
using ImgCs.Codecs.Jpeg.Kernels;
using ImgCs.Core;
using ImgCs.Core.Huffman;
using ImgCs.Core.Memory;

namespace ImgCs.Codecs.Jpeg;

internal static class JpegCodec
{
    public static bool TryReadInfo(ReadOnlySpan<byte> data, out ImageInfo info, out DecodeError error)
    {
        info = default;
        if (!JpegParser.TryParse(data, out var file, out error)) return false;

        info = new ImageInfo(
            ImageFormat.Jpeg,
            file.Frame.Width,
            file.Frame.Height,
            bitsPerChannel: 8,
            hasAlpha: false,
            isInterlaced: file.Frame.Progressive);
        return true;
    }

    public static bool TryDecodeInto(ReadOnlySpan<byte> data, Span<byte> destination, int stride, out ImageInfo info, out DecodeError error)
    {
        info = default;
        if (!JpegParser.TryParse(data, out var file, out error)) return false;

        var frame = file.Frame;
        info = new ImageInfo(ImageFormat.Jpeg, frame.Width, frame.Height, bitsPerChannel: 8, hasAlpha: false, isInterlaced: frame.Progressive);

        var required = (long)stride * (frame.Height - 1) + frame.Width * 4L;
        if (stride < frame.Width * 4 || destination.Length < required)
        {
            error = DecodeError.DestinationTooSmall;
            return false;
        }

        return frame.Progressive
            ? JpegProgressiveDecoder.TryDecode(file, data, destination, stride, out error)
            : JpegBaselineDecoder.TryDecode(file, data, destination, stride, out error);
    }
}

/// <summary>Zigzag 顺序到自然顺序的映射（T.81 Figure A.6）。</summary>
internal static class ZigZag
{
    public static readonly byte[] ToNatural =
    [
        0, 1, 8, 16, 9, 2, 3, 10,
        17, 24, 32, 25, 18, 11, 4, 5,
        12, 19, 26, 33, 40, 48, 41, 34,
        27, 20, 13, 6, 7, 14, 21, 28,
        35, 42, 49, 56, 57, 50, 43, 36,
        29, 22, 15, 23, 30, 37, 44, 51,
        58, 59, 52, 45, 38, 31, 39, 46,
        53, 60, 61, 54, 47, 55, 62, 63,
    ];
}

/// <summary>单个分量的条带缓冲：两个槽位（当前/上一 MCU 行）与上一条带的末行（垂直滤波上光晕）。</summary>
internal sealed class ComponentPlane : IDisposable
{
    public ComponentPlane(JpegComponent component, int blocksWide, int stripHeight)
    {
        Component = component;
        BlocksWide = blocksWide;
        StripStride = blocksWide * 8;
        StripHeight = stripHeight;
        Slot0 = BufferPool.Rent(StripStride * StripHeight);
        Slot1 = BufferPool.Rent(StripStride * StripHeight);
        SavedLastRow = BufferPool.Rent(StripStride);
        Coefficients = ArrayPool<int>.Shared.Rent(blocksWide * stripHeight * 8);
    }

    public JpegComponent Component { get; }

    public int BlocksWide { get; }

    public int StripStride { get; }

    /// <summary>条带覆盖的像素行数：该分量的垂直采样率 × 8。</summary>
    public int StripHeight { get; }

    public byte[] Slot0 { get; }

    public byte[] Slot1 { get; }

    public byte[] SavedLastRow { get; }

    public int[] Coefficients { get; }

    public byte[] Slot(int mcuRow) => (mcuRow & 1) == 0 ? Slot0 : Slot1;

    public void Dispose()
    {
        BufferPool.Return(Slot0);
        BufferPool.Return(Slot1);
        BufferPool.Return(SavedLastRow);
        ArrayPool<int>.Shared.Return(Coefficients);
    }
}

/// <summary>基线（SOF0）与扩展顺序（SOF1）解码；两者共用本路径，仅段标记与表选择不同。</summary>
internal static class JpegBaselineDecoder
{
    internal static bool CaptureCoefficients;
    internal static readonly List<int[]> BaselineBlocks = [];


    public static bool TryDecode(JpegFile file, ReadOnlySpan<byte> data, Span<byte> destination, int stride, out DecodeError error)
    {
        error = DecodeError.None;
        var frame = file.Frame;

        if (file.Scans.Count != 1)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        var scan = file.Scans[0];
        if (scan.ComponentCount != frame.ComponentCount)
        {
            // 基线允许非交错扫描（每分量一个扫描）；首版只接受交错扫描。
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        if (!ValidateSampling(frame, out error)) return false;
        if (!ValidateTables(scan, out error)) return false;

        var planes = new ComponentPlane[frame.ComponentCount];
        var scratch = new int[512];
        var dcPredictors = new int[frame.ComponentCount];

        try
        {
            for (var c = 0; c < planes.Length; c++)
            {
                var component = frame.Components[c];
                planes[c] = new ComponentPlane(component, frame.McuColumns * component.HorizontalSampling, component.VerticalSampling * 8);
            }

            var writer = new JpegRowWriter(frame, planes);

            var entropy = data[scan.EntropyStart..scan.EntropyEnd];
            var reader = new EntropyBitReader(entropy);
            var mcuSinceRestart = 0;
            var mcuIndex = 0;

            for (var mcuRow = 0; mcuRow < frame.McuRows; mcuRow++)
            {
                for (var mcuX = 0; mcuX < frame.McuColumns; mcuX++)
                {
                    if (scan.RestartInterval > 0 && mcuIndex > 0 && mcuIndex % scan.RestartInterval == 0)
                    {
                        if (!Restart(ref reader, ref entropy, dcPredictors, out error)) return false;
                        mcuSinceRestart = 0;
                    }

                    if (!DecodeMcu(scan, frame, ref reader, mcuX, planes, dcPredictors, out error)) return false;
                    mcuIndex++;
                    mcuSinceRestart++;
                }

                _ = mcuSinceRestart;
                TransformMcuRow(frame, planes, mcuRow, scratch);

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

            return true;
        }
        finally
        {
            foreach (var plane in planes) plane?.Dispose();
        }
    }

    internal static bool ValidateSampling(JpegFrame frame, out DecodeError error)
    {
        error = DecodeError.None;
        if (frame.Components[0].HorizontalSampling != frame.MaxHorizontalSampling ||
            frame.Components[0].VerticalSampling != frame.MaxVerticalSampling)
        {
            // 首版要求亮度分量取最大采样率（标准 JPEG 的通常形态）。
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        foreach (var component in frame.Components)
        {
            var horizontalFactor = frame.MaxHorizontalSampling / component.HorizontalSampling;
            var verticalFactor = frame.MaxVerticalSampling / component.VerticalSampling;
            if (frame.MaxHorizontalSampling % component.HorizontalSampling != 0 ||
                frame.MaxVerticalSampling % component.VerticalSampling != 0)
            {
                error = DecodeError.UnsupportedFeature;
                return false;
            }

            if (horizontalFactor > 2 || verticalFactor > 2)
            {
                // 首版只实现 2 倍上采样（4:2:0 / 4:2:2 / 4:4:4）。
                error = DecodeError.UnsupportedFeature;
                return false;
            }
        }

        return true;
    }

    internal static bool ValidateTables(JpegScan scan, out DecodeError error)
    {
        error = DecodeError.None;
        for (var i = 0; i < scan.ComponentCount; i++)
        {
            var component = scan.Components[i];
            var needsDc = scan.SpectralStart == 0;
            var needsAc = scan.SpectralEnd > 0;
            if ((needsDc && scan.DcTables[component.DcTableId] is null) ||
                (needsAc && scan.AcTables[component.AcTableId] is null) ||
                !scan.QuantTables[component.ComponentQuantTableId].Defined)
            {
                error = DecodeError.InvalidData;
                return false;
            }
        }

        return true;
    }

    private static bool DecodeMcu(JpegScan scan, JpegFrame frame, ref EntropyBitReader reader, int mcuX, ComponentPlane[] planes, int[] dcPredictors, out DecodeError error)
    {
        error = DecodeError.None;

        for (var c = 0; c < frame.ComponentCount; c++)
        {
            var component = frame.Components[c];
            var plane = planes[c];
            var dcTable = scan.DcTables[component.DcTableId];
            var acTable = scan.AcTables[component.AcTableId];
            var quant = scan.QuantTables[component.QuantTableId];
            if (dcTable is null || acTable is null || !quant.Defined)
            {
                error = DecodeError.InvalidData;
                return false;
            }

            for (var by = 0; by < component.VerticalSampling; by++)
            {
                for (var bx = 0; bx < component.HorizontalSampling; bx++)
                {
                    var blockIndex = by * plane.BlocksWide + mcuX * component.HorizontalSampling + bx;
                    var coefficients = plane.Coefficients.AsSpan(blockIndex * 64, 64);
                    if (!DecodeBlock(ref reader, dcTable, acTable, quant, coefficients, ref dcPredictors[c]))
                    {
                        error = DecodeError.InvalidData;
                        return false;
                    }
                }
            }
        }

        return true;
    }

    private static bool DecodeBlock(
        ref EntropyBitReader reader,
        JpegHuffmanTable dcTable,
        JpegHuffmanTable acTable,
        JpegQuantTable quant,
        Span<int> coefficients,
        ref int dcPredictor)
    {
        coefficients.Clear();

        if (!dcTable.TryDecode(ref reader, out var dcSymbol) || dcSymbol > 11) return false;
        if (dcSymbol > 0)
        {
            if (!reader.TryReadBits(dcSymbol, out var dcBits)) return false;
            dcPredictor += Extend(dcBits, dcSymbol);
        }

        coefficients[0] = dcPredictor * quant.Values[0];
        if (CaptureCoefficients) BaselineBlocks.Add(coefficients.ToArray());

        for (var k = 1; k < 64;)
        {
            if (!acTable.TryDecode(ref reader, out var symbol)) return false;
            var run = symbol >> 4;
            var size = symbol & 0x0F;

            if (size == 0)
            {
                if (run == 15)
                {
                    k += 16;
                    continue;
                }

                break; // EOB
            }

            k += run;
            if (k > 63) return false;
            if (!reader.TryReadBits(size, out var bits)) return false;

            var value = Extend(bits, size);
            coefficients[ZigZag.ToNatural[k]] = value * quant.Values[k];
            k++;
        }

        if (CaptureCoefficients) BaselineBlocks.Add(coefficients.ToArray());
        return true;
    }

    private static int Extend(int bits, int size)
    {
        var threshold = 1 << (size - 1);
        return bits >= threshold ? bits : bits - (1 << size) + 1;
    }

    private static bool Restart(ref EntropyBitReader reader, ref ReadOnlySpan<byte> entropy, int[] dcPredictors, out DecodeError error)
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
        entropy = entropy[(position + 2)..];
        reader = new EntropyBitReader(entropy);
        return true;
    }

    private static void TransformMcuRow(JpegFrame frame, ComponentPlane[] planes, int mcuRow, int[] scratch)
    {
        for (var c = 0; c < frame.ComponentCount; c++)
        {
            var component = frame.Components[c];
            var plane = planes[c];
            var strip = plane.Slot(mcuRow);

            for (var by = 0; by < component.VerticalSampling; by++)
            {
                var sourceBase = by * plane.BlocksWide;
                var destinationOffset = by * 8 * plane.StripStride;
                var block = 0;
                while (block + 8 <= plane.BlocksWide)
                {
                    Idct.TransformBatch8(
                        plane.Coefficients.AsSpan((sourceBase + block) * 64, 8 * 64),
                        64,
                        scratch,
                        strip,
                        destinationOffset + block * 8,
                        plane.StripStride,
                        8);
                    block += 8;
                }

                for (; block < plane.BlocksWide; block++)
                {
                    Idct.Transform(
                        plane.Coefficients.AsSpan((sourceBase + block) * 64, 64),
                        scratch,
                        strip,
                        destinationOffset + block * 8,
                        plane.StripStride);
                }
            }
        }
    }
}
