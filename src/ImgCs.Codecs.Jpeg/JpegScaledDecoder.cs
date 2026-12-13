// JPEG DCT 缩放解码（ADR-019 / ADR-020）：按 ScaleDenom ∈ {2,4,8} 只解每块左上 N×N 系数。
// N = 8 / ScaleDenom：N=1（1/8）退化为「取 DC」，N=2/4 走缩减 IDCT。
// 输出尺寸为 ceil(width/ScaleDenom) × ceil(height/ScaleDenom)。
// 任意色度采样率统一成立：各分量平面按采样率缩放后，色度按 maxH/H、maxV/V 最近邻放大。
using ImgCs.Codecs.Jpeg.Kernels;
using ImgCs.Core;

namespace ImgCs.Codecs.Jpeg;

internal static class JpegScaledDecoder
{
    /// <summary>该 frame 是否支持缩放解码：只排除分量数异常（1 灰度或 3 彩色）。</summary>
    public static bool IsSupported(JpegFrame frame) => frame.ComponentCount is 1 or 3;

    /// <summary>缩放后的输出尺寸。</summary>
    public static (int Width, int Height) GetScaledSize(JpegFrame frame, int scaleDenom) =>
        ((frame.Width + scaleDenom - 1) / scaleDenom, (frame.Height + scaleDenom - 1) / scaleDenom);

    public static bool TryDecode(
        JpegFile file,
        ReadOnlySpan<byte> data,
        Span<byte> destination,
        int stride,
        int scaleDenom,
        out DecodeError error,
        int bytesPerPixel = 4)
    {
        error = DecodeError.None;
        var frame = file.Frame;

        if (!IsSupported(frame))
        {
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        if (scaleDenom is not (2 or 4 or 8))
        {
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        // TP13-a：目标布局只接受 1（Gray8）/3（Rgb24）/4（RGBA8）。其余（含 16 位与
        // BGR/BGRA）由门面中转层处理，解码器显式拒绝，避免按错误 bpp 写出。
        if (bytesPerPixel is not (1 or 3 or 4))
        {
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        if (bytesPerPixel == 1 && frame.ComponentCount != 1)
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

        var blockSize = 8 / scaleDenom;
        var (scaledWidth, scaledHeight) = GetScaledSize(frame, scaleDenom);
        var components = frame.ComponentCount;
        var maxH = frame.MaxHorizontalSampling;
        var maxV = frame.MaxVerticalSampling;

        // 每分量平面尺寸 = MCU 数 × 采样率 × 每块输出边长。
        var planeWidths = new int[components];
        var planeHeights = new int[components];
        var planes = new byte[components][];
        for (var c = 0; c < components; c++)
        {
            var component = frame.Components[c];
            planeWidths[c] = frame.McuColumns * component.HorizontalSampling * blockSize;
            planeHeights[c] = frame.McuRows * component.VerticalSampling * blockSize;
            planes[c] = new byte[planeWidths[c] * planeHeights[c]];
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

                    var plane = planes[c];
                    var planeWidth = planeWidths[c];

                    // 与整图路径相同的 MCU 内顺序：分量 → 行 → 列。
                    // AC 系数必须被消费（熵流连续），但只用左上 N×N。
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

                            var planeX = (mcuX * component.HorizontalSampling + bx) * blockSize;
                            var planeY = (mcuRow * component.VerticalSampling + by) * blockSize;
                            var blockOffset = planeY * planeWidth + planeX;

                            if (blockSize == 1)
                            {
                                plane[blockOffset] = DcToPixel(coefficients[0]);
                            }
                            else
                            {
                                JpegReducedIdct.Transform(blockSize, coefficients, plane, blockOffset, planeWidth);
                            }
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

        // Rgb24 直写：与整图 JpegRowWriter 同形态——4 字节内核产一行再剥 alpha（单行中转）。
        var rgbaLine = bytesPerPixel == 3 ? new byte[scaledWidth * 4] : null;

        for (var y = 0; y < scaledHeight; y++)
        {
            var destinationRow = destination.Slice(y * stride, scaledWidth * bytesPerPixel);

            if (components == 1)
            {
                FillRow(planes[0], planeWidths[0], planeHeights[0], horizontalRatios[0], verticalRatios[0], y, yRow, scaledWidth);
                if (bytesPerPixel == 1)
                {
                    yRow.AsSpan(0, scaledWidth).CopyTo(destinationRow);
                }
                else if (bytesPerPixel == 3)
                {
                    for (var x = 0; x < scaledWidth; x++)
                    {
                        var gray = yRow[x];
                        destinationRow[x * 3] = gray;
                        destinationRow[x * 3 + 1] = gray;
                        destinationRow[x * 3 + 2] = gray;
                    }
                }
                else
                {
                    ColorConvert.GrayToRgba(yRow.AsSpan(0, scaledWidth), destinationRow, scaledWidth);
                }

                continue;
            }

            FillRow(planes[0], planeWidths[0], planeHeights[0], horizontalRatios[0], verticalRatios[0], y, yRow, scaledWidth);
            FillRow(planes[1], planeWidths[1], planeHeights[1], horizontalRatios[1], verticalRatios[1], y, cbRow, scaledWidth);
            FillRow(planes[2], planeWidths[2], planeHeights[2], horizontalRatios[2], verticalRatios[2], y, crRow, scaledWidth);

            if (bytesPerPixel == 3)
            {
                ColorConvert.YCbCrToRgba(
                    yRow.AsSpan(0, scaledWidth),
                    cbRow.AsSpan(0, scaledWidth),
                    crRow.AsSpan(0, scaledWidth),
                    rgbaLine!.AsSpan(),
                    scaledWidth);
                var line = rgbaLine!;
                for (var x = 0; x < scaledWidth; x++)
                {
                    destinationRow[x * 3] = line[x * 4];
                    destinationRow[x * 3 + 1] = line[x * 4 + 1];
                    destinationRow[x * 3 + 2] = line[x * 4 + 2];
                }
            }
            else
            {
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

    /// <summary>把某分量的平面按最近邻放大到一行输出宽度。</summary>
    private static void FillRow(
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
    /// 反量化后的 DC → 8 位像素（仅 1/8 档使用）。8×8 IDCT 在只取 DC 时退化为
    /// <c>round(DC / 8) + 128</c>（T.81 的 level shift 与 1/8 归一化系数）。
    /// </summary>
    internal static byte DcToPixel(int dc)
    {
        var value = ((dc + 4) >> 3) + 128;
        return value <= 0 ? (byte)0 : value >= 255 ? (byte)255 : (byte)value;
    }
}
