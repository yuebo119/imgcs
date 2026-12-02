// JPEG 1/8 DCT 缩放解码（ADR-019 / ADR-020）：只取每个 8×8 块的反量化 DC，
// IDCT 退化为「round(DC/8) + 128」。1/8 时每块恰好对应一个输出像素，
// 因此亮度平面天然是 McuColumns×H × McuRows×V，色度按各自采样率缩小后最近邻上采样。
// 这套逻辑对 4:4:4 / 4:2:2 / 4:2:0 / 灰度统一成立，不需要按采样率分派。
using ImgCs.Codecs.Jpeg.Kernels;
using ImgCs.Core;

namespace ImgCs.Codecs.Jpeg;

internal static class JpegScaledDecoder
{
    /// <summary>该 frame 是否支持 1/8 缩放：只排除分量数异常（1 灰度或 3 彩色）。</summary>
    public static bool IsSupported(JpegFrame frame) => frame.ComponentCount is 1 or 3;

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
        var components = frame.ComponentCount;
        var maxH = frame.MaxHorizontalSampling;
        var maxV = frame.MaxVerticalSampling;

        // 每分量平面尺寸 = MCU 数 × 该分量的采样率（1/8 时每块一个像素）。
        var planeWidths = new int[components];
        var planeHeights = new int[components];
        var dcPlanes = new byte[components][];
        for (var c = 0; c < components; c++)
        {
            var component = frame.Components[c];
            planeWidths[c] = frame.McuColumns * component.HorizontalSampling;
            planeHeights[c] = frame.McuRows * component.VerticalSampling;
            dcPlanes[c] = new byte[planeWidths[c] * planeHeights[c]];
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

                    var plane = dcPlanes[c];
                    var planeWidth = planeWidths[c];

                    // 与整图路径相同的 MCU 内顺序：分量 → 行 → 列。
                    // 每块的 AC 系数必须被消费（熵流连续），但只保留反量化后的 DC。
                    for (var by = 0; by < component.VerticalSampling; by++)
                    {
                        for (var bx = 0; bx < component.HorizontalSampling; bx++)
                        {
                            if (!JpegBaselineDecoder.DecodeBlockForScale(
                                    ref reader, dcTable, acTable, quant, coefficients, ref dcPredictors[c]))
                            {
                                error = DecodeError.InvalidData;
                                return false;
                            }

                            var planeX = mcuX * component.HorizontalSampling + bx;
                            var planeY = mcuRow * component.VerticalSampling + by;
                            plane[planeY * planeWidth + planeX] = DcToPixel(coefficients[0]);
                        }
                    }
                }

                mcuIndex++;
            }
        }

        // 组装：按输出坐标从各分量平面做最近邻取样，再喂给既有色彩转换。
        var yRow = new byte[scaledWidth];
        var cbRow = new byte[scaledWidth];
        var crRow = new byte[scaledWidth];
        var horizontalRatios = new int[components];
        var verticalRatios = new int[components];
        for (var c = 0; c < components; c++)
        {
            horizontalRatios[c] = maxH / frame.Components[c].HorizontalSampling;
            verticalRatios[c] = maxV / frame.Components[c].VerticalSampling;
        }

        for (var by = 0; by < scaledHeight; by++)
        {
            var destinationRow = destination.Slice(by * stride, scaledWidth * 4);

            if (components == 1)
            {
                var plane = dcPlanes[0];
                var planeWidth = planeWidths[0];
                var ratioH = horizontalRatios[0];
                var ratioV = verticalRatios[0];
                var planeY = by / ratioV;
                if (planeY >= planeHeights[0]) planeY = planeHeights[0] - 1;
                for (var bx = 0; bx < scaledWidth; bx++)
                {
                    var planeX = bx / ratioH;
                    if (planeX >= planeWidth) planeX = planeWidth - 1;
                    yRow[bx] = plane[planeY * planeWidth + planeX];
                }

                ColorConvert.GrayToRgba(yRow.AsSpan(0, scaledWidth), destinationRow, scaledWidth);
                continue;
            }

            FillChromaRow(dcPlanes[0], planeWidths[0], planeHeights[0], horizontalRatios[0], verticalRatios[0], by, yRow, scaledWidth);
            FillChromaRow(dcPlanes[1], planeWidths[1], planeHeights[1], horizontalRatios[1], verticalRatios[1], by, cbRow, scaledWidth);
            FillChromaRow(dcPlanes[2], planeWidths[2], planeHeights[2], horizontalRatios[2], verticalRatios[2], by, crRow, scaledWidth);

            ColorConvert.YCbCrToRgba(
                yRow.AsSpan(0, scaledWidth),
                cbRow.AsSpan(0, scaledWidth),
                crRow.AsSpan(0, scaledWidth),
                destinationRow,
                scaledWidth);
        }

        return true;
    }

    /// <summary>把某分量的 DC 平面按最近邻放大到一行输出宽度。</summary>
    private static void FillChromaRow(
        byte[] plane,
        int planeWidth,
        int planeHeight,
        int horizontalRatio,
        int verticalRatio,
        int outputY,
        byte[] row,
        int width)
    {
        var planeY = outputY / verticalRatio;
        if (planeY >= planeHeight) planeY = planeHeight - 1;
        var baseIndex = planeY * planeWidth;
        for (var x = 0; x < width; x++)
        {
            var planeX = x / horizontalRatio;
            if (planeX >= planeWidth) planeX = planeWidth - 1;
            row[x] = plane[baseIndex + planeX];
        }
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
