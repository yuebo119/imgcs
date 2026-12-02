// JPEG 1/8 DCT 缩放解码（ADR-019）：只取每个 8×8 块的 DC 系数，
// IDCT 退化为「DC/8 + 128」，输出尺寸为 ceil(width/8) × ceil(height/8)。
// 只支持 4:4:4 与灰度：4:2:0 需要色度平面也是 1/8，而上采样按原始比例硬编码，留给后续。
using ImgCs.Codecs.Jpeg.Kernels;
using ImgCs.Core;

namespace ImgCs.Codecs.Jpeg;

internal static class JpegScaledDecoder
{
    /// <summary>该 frame 是否适合 1/8 缩放（4:4:4 或灰度）。</summary>
    public static bool IsSupported(JpegFrame frame) =>
        frame.ComponentCount is 1 or 3 &&
        frame.MaxHorizontalSampling == 1 &&
        frame.MaxVerticalSampling == 1;

    /// <summary>1/8 缩放后的输出尺寸。</summary>
    public static (int Width, int Height) GetScaledSize(JpegFrame frame) =>
        ((frame.Width + 7) / 8, (frame.Height + 7) / 8);

    public static bool TryDecode(
        JpegFile file,
        ReadOnlySpan<byte> data,
        Span<byte> destination,
        int stride,
        out DecodeError error)
    {
        error = DecodeError.None;
        var frame = file.Frame;

        if (!IsSupported(frame))
        {
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        if (file.Scans.Count != 1)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        var scan = file.Scans[0];
        if (scan.ComponentCount != frame.ComponentCount)
        {
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        // 复用基线解码器的采样与表校验，保持与整图路径同一套合法性判据。
        if (!JpegBaselineDecoder.ValidateSampling(frame, out error)) return false;
        if (!JpegBaselineDecoder.ValidateTables(scan, out error)) return false;

        var scaledWidth = (frame.Width + 7) / 8;
        var scaledHeight = (frame.Height + 7) / 8;
        var blocksWide = frame.McuColumns;
        var components = frame.ComponentCount;

        // 每个 MCU 在 1/8 下就是一个像素，因此每分量只需一行 DC。
        var dcPlanes = new byte[components][];
        for (var c = 0; c < components; c++)
        {
            dcPlanes[c] = new byte[blocksWide * frame.McuRows];
        }

        var dcPredictors = new int[components];
        // 用数组而非 stackalloc：EntropyBitReader 是 ref struct，跨调用传 Span 会触发
        // 编译器的作用域限制（CS8350/CS8352）。64 个 int 的分配可忽略。
        var coefficients = new int[64];

        var entropy = data[scan.EntropyStart..scan.EntropyEnd];
        var reader = new EntropyBitReader(entropy);
        var mcuIndex = 0;

        for (var mcuRow = 0; mcuRow < frame.McuRows; mcuRow++)
        {
            for (var mcuX = 0; mcuX < frame.McuColumns; mcuX++)
            {
                if (scan.RestartInterval > 0 && mcuIndex > 0 && mcuIndex % scan.RestartInterval == 0)
                {
                    if (!JpegBaselineDecoder.RestartForScale(ref reader, ref entropy, dcPredictors, out error)) return false;
                }

                for (var c = 0; c < components; c++)
                {
                    var component = frame.Components[c];
                    var dcTable = scan.DcTables[component.DcTableId];
                    var acTable = scan.AcTables[component.AcTableId];
                    var quant = scan.QuantTables[component.QuantTableId];
                    if (dcTable is null || acTable is null || !quant.Defined)
                    {
                        error = DecodeError.InvalidData;
                        return false;
                    }

                    // AC 系数必须被消费（熵流连续），但结果不保留：只取反量化后的 DC。
                    if (!JpegBaselineDecoder.DecodeBlockForScale(
                            ref reader, dcTable, acTable, quant, coefficients, ref dcPredictors[c]))
                    {
                        error = DecodeError.InvalidData;
                        return false;
                    }

                    dcPlanes[c][mcuRow * blocksWide + mcuX] = DcToPixel(coefficients[0]);
                }

                mcuIndex++;
            }
        }

        // 组装：把 DC 平面按行喂给既有色彩转换，避免另写一份 YCbCr 公式。
        var yRow = new byte[scaledWidth];
        var cbRow = new byte[scaledWidth];
        var crRow = new byte[scaledWidth];
        for (var by = 0; by < scaledHeight; by++)
        {
            var baseIndex = by * blocksWide;
            if (components == 1)
            {
                for (var bx = 0; bx < scaledWidth; bx++) yRow[bx] = dcPlanes[0][baseIndex + bx];
                var destinationRow = destination.Slice(by * stride, scaledWidth * 4);
                ColorConvert.GrayToRgba(yRow.AsSpan(0, scaledWidth), destinationRow, scaledWidth);
            }
            else
            {
                for (var bx = 0; bx < scaledWidth; bx++)
                {
                    yRow[bx] = dcPlanes[0][baseIndex + bx];
                    cbRow[bx] = dcPlanes[1][baseIndex + bx];
                    crRow[bx] = dcPlanes[2][baseIndex + bx];
                }

                var destinationRow = destination.Slice(by * stride, scaledWidth * 4);
                ColorConvert.YCbCrToRgba(
                    yRow.AsSpan(0, scaledWidth),
                    cbRow.AsSpan(0, scaledWidth),
                    crRow.AsSpan(0, scaledWidth),
                    destinationRow,
                    scaledWidth);
            }
        }

        return true;
    }

    /// <summary>
    /// 反量化后的 DC → 8 位像素。8×8 IDCT 在只取 DC 时退化为
    /// <c>round(DC / 8) + 128</c>（T.81 的 level shift 与 1/8 归一化系数）。
    /// </summary>
    internal static byte DcToPixel(int dc)
    {
        var value = ((dc + 4) >> 3) + 128;
        return value <= 0 ? (byte)0 : value >= 255 ? (byte)255 : (byte)value;
    }
}
