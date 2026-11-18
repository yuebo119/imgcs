// 测试侧的双精度 JPEG 解码参考（requirements 2.4）：熵解码沿整数路径，反量化、IDCT、上采样与色彩转换全部双精度。
// 只进测试工程，不进 src/（ADR-005）。整图缓冲、逐点计算，正确性优先，不作为性能基线。
using ImgCs;
using ImgCs.Codecs.Jpeg;
using ImgCs.Core;
using ImgCs.Core.Huffman;

namespace ImgCs.TestKit;

public static class JpegFloatReference
{
    private static readonly double[] Cos = BuildCos();

    private static double[] BuildCos()
    {
        var table = new double[64];
        for (var i = 0; i < 8; i++)
        {
            for (var u = 0; u < 8; u++)
            {
                var c = u == 0 ? 1.0 / Math.Sqrt(2) : 1.0;
                table[i * 8 + u] = c * Math.Cos((2 * i + 1) * u * Math.PI / 16);
            }
        }

        return table;
    }

    /// <summary>解码为 RGBA8（逐像素四舍五入）。仅支持基线与扩展顺序（SOF0/SOF1）交错扫描。</summary>
    public static bool TryDecode(ReadOnlySpan<byte> data, out ImageInfo info, out byte[] rgba)
    {
        info = default;
        rgba = [];

        if (!JpegParser.TryParse(data, out var file, out _)) return false;
        var frame = file.Frame;
        if (frame.Progressive || file.Scans.Count != 1) return false;

        var scan = file.Scans[0];
        if (scan.ComponentCount != frame.ComponentCount) return false;

        var componentCount = frame.ComponentCount;
        var planes = new double[componentCount][];
        var planeWidths = new int[componentCount];
        var planeHeights = new int[componentCount];

        for (var c = 0; c < componentCount; c++)
        {
            var component = frame.Components[c];
            planeWidths[c] = frame.McuColumns * component.HorizontalSampling * 8;
            planeHeights[c] = frame.McuRows * component.VerticalSampling * 8;
            planes[c] = new double[planeWidths[c] * planeHeights[c]];
        }

        if (!DecodePlanes(file, scan, data, planes, planeWidths)) return false;

        var output = new byte[frame.Width * frame.Height * 4];
        var cbRow = new double[frame.Width];
        var crRow = new double[frame.Width];

        for (var y = 0; y < frame.Height; y++)
        {
            var yRow = ComponentRow(planes[0], planeWidths[0], planeHeights[0], frame.Components[0], frame, y);

            if (componentCount == 1)
            {
                for (var x = 0; x < frame.Width; x++)
                {
                    var v = Round(yRow[x]);
                    var offset = (y * frame.Width + x) * 4;
                    output[offset] = v;
                    output[offset + 1] = v;
                    output[offset + 2] = v;
                    output[offset + 3] = 255;
                }

                continue;
            }

            var cb = ComponentRow(planes[1], planeWidths[1], planeHeights[1], frame.Components[1], frame, y);
            var cr = ComponentRow(planes[2], planeWidths[2], planeHeights[2], frame.Components[2], frame, y);
            ResampleHorizontal(cb, planeWidths[1], frame.Width, cbRow);
            ResampleHorizontal(cr, planeWidths[2], frame.Width, crRow);

            for (var x = 0; x < frame.Width; x++)
            {
                var luma = yRow[x];
                var blue = cbRow[x] - 128;
                var red = crRow[x] - 128;
                var offset = (y * frame.Width + x) * 4;
                output[offset] = Round(luma + 1.402 * red);
                output[offset + 1] = Round(luma - 0.344136 * blue - 0.714136 * red);
                output[offset + 2] = Round(luma + 1.772 * blue);
                output[offset + 3] = 255;
            }
        }

        info = new ImageInfo(ImageFormat.Jpeg, frame.Width, frame.Height, bitsPerChannel: 8, hasAlpha: false, isInterlaced: false);
        rgba = output;
        return true;
    }

    private static bool DecodePlanes(JpegFile file, JpegScan scan, ReadOnlySpan<byte> data, double[][] planes, int[] planeWidths)
    {
        var frame = file.Frame;
        var entropy = data[scan.EntropyStart..scan.EntropyEnd];
        var reader = new EntropyBitReader(entropy);
        var dcPredictors = new int[frame.ComponentCount];
        var mcuIndex = 0;
        var coefficients = new int[64];

        for (var mcuRow = 0; mcuRow < frame.McuRows; mcuRow++)
        {
            for (var mcuX = 0; mcuX < frame.McuColumns; mcuX++)
            {
                if (scan.RestartInterval > 0 && mcuIndex > 0 && mcuIndex % scan.RestartInterval == 0)
                {
                    var position = reader.AlignToByteAndGetPosition();
                    if (position + 1 >= entropy.Length || entropy[position] != 0xFF || entropy[position + 1] is < 0xD0 or > 0xD7) return false;
                    Array.Clear(dcPredictors);
                    entropy = entropy[(position + 2)..];
                    reader = new EntropyBitReader(entropy);
                }

                for (var c = 0; c < frame.ComponentCount; c++)
                {
                    var component = frame.Components[c];
                    var dcTable = scan.DcTables[component.DcTableId];
                    var acTable = scan.AcTables[component.AcTableId];
                    var quant = scan.QuantTables[component.QuantTableId];
                    if (dcTable is null || acTable is null) return false;

                    for (var by = 0; by < component.VerticalSampling; by++)
                    {
                        for (var bx = 0; bx < component.HorizontalSampling; bx++)
                        {
                            if (!DecodeBlock(ref reader, dcTable, acTable, ref dcPredictors[c], coefficients)) return false;
                            var baseY = (mcuRow * component.VerticalSampling + by) * 8;
                            var baseX = (mcuX * component.HorizontalSampling + bx) * 8;
                            StoreBlockIdct(coefficients, quant, planes[c], planeWidths[c], baseY, baseX);
                        }
                    }
                }

                mcuIndex++;
            }
        }

        return true;
    }

    private static bool DecodeBlock(ref EntropyBitReader reader, JpegHuffmanTable dcTable, JpegHuffmanTable acTable, ref int dcPredictor, int[] coefficients)
    {
        Array.Clear(coefficients);
        if (!dcTable.TryDecode(ref reader, out var dcSymbol) || dcSymbol > 11) return false;
        if (dcSymbol > 0)
        {
            if (!reader.TryReadBits(dcSymbol, out var dcBits)) return false;
            dcPredictor += Extend(dcBits, dcSymbol);
        }

        coefficients[0] = dcPredictor;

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

                return true;
            }

            k += run;
            if (k > 63) return false;
            if (!reader.TryReadBits(size, out var bits)) return false;
            coefficients[ImageZigzag[k]] = Extend(bits, size);
            k++;
        }

        return true;
    }

    /// <summary>反量化 + 双精度 8×8 IDCT（逐点求和），写入分量平面。</summary>
    private static void StoreBlockIdct(int[] raw, JpegQuantTable quant, double[] plane, int planeWidth, int baseY, int baseX)
    {
        Span<double> dequantized = stackalloc double[64];
        for (var natural = 0; natural < 64; natural++)
        {
            dequantized[natural] = (double)raw[natural] * quant.Values[ZigzagOfNatural[natural]];
        }

        for (var y = 0; y < 8; y++)
        {
            for (var x = 0; x < 8; x++)
            {
                var sum = 0.0;
                for (var v = 0; v < 8; v++)
                {
                    var vertical = Cos[y * 8 + v];
                    for (var u = 0; u < 8; u++)
                    {
                        var f = dequantized[v * 8 + u];
                        if (f == 0) continue;
                        sum += f * Cos[x * 8 + u] * vertical;
                    }
                }

                plane[(baseY + y) * planeWidth + baseX + x] = sum / 4.0 + 128;
            }
        }
    }

    /// <summary>取某输出行对应的分量行；垂直方向按 2 倍三角滤波（与生产实现同相位）。</summary>
    private static double[] ComponentRow(double[] plane, int planeWidth, int planeHeight, JpegComponent component, JpegFrame frame, int y)
    {
        var sourceRow = y * component.VerticalSampling / frame.MaxVerticalSampling;
        var row = new double[planeWidth];

        if (component.VerticalSampling == frame.MaxVerticalSampling)
        {
            Array.Copy(plane, sourceRow * planeWidth, row, 0, planeWidth);
            return row;
        }

        var even = (y & 1) == 0;
        var neighbourRow = even
            ? (sourceRow > 0 ? sourceRow - 1 : sourceRow)
            : (sourceRow + 1 < planeHeight ? sourceRow + 1 : sourceRow);

        for (var i = 0; i < planeWidth; i++)
        {
            row[i] = (3 * plane[sourceRow * planeWidth + i] + plane[neighbourRow * planeWidth + i]) / 4.0;
        }

        return row;
    }

    /// <summary>水平 2 倍三角滤波（与生产实现同相位）；源宽大于目标一半时按目标裁剪。</summary>
    private static void ResampleHorizontal(double[] source, int sourceWidth, int targetWidth, double[] destination)
    {
        if (sourceWidth >= targetWidth)
        {
            Array.Copy(source, destination, targetWidth);
            return;
        }

        for (var i = 0; i < sourceWidth; i++)
        {
            var current = source[i];
            var left = source[i == 0 ? 0 : i - 1];
            var right = source[i + 1 >= sourceWidth ? sourceWidth - 1 : i + 1];
            if (2 * i < targetWidth) destination[2 * i] = (3 * current + left) / 4.0;
            if (2 * i + 1 < targetWidth) destination[2 * i + 1] = (3 * current + right) / 4.0;
        }
    }

    private static int Extend(int bits, int size)
    {
        var threshold = 1 << (size - 1);
        return bits >= threshold ? bits : bits - (1 << size) + 1;
    }

    private static byte Round(double value)
    {
        var rounded = (int)Math.Round(value, MidpointRounding.AwayFromZero);
        return (byte)(rounded < 0 ? 0 : rounded > 255 ? 255 : rounded);
    }

    private static readonly int[] ImageZigzag =
    [
        0, 1, 8, 16, 9, 2, 3, 10, 17, 24, 32, 25, 18, 11, 4, 5,
        12, 19, 26, 33, 40, 48, 41, 34, 27, 20, 13, 6, 7, 14, 21, 28,
        35, 42, 49, 56, 57, 50, 43, 36, 29, 22, 15, 23, 30, 37, 44, 51,
        58, 59, 52, 45, 38, 31, 39, 46, 53, 60, 61, 54, 47, 55, 62, 63,
    ];

    private static readonly int[] ZigzagOfNatural = BuildZigzagOfNatural();

    private static int[] BuildZigzagOfNatural()
    {
        var map = new int[64];
        for (var zigzag = 0; zigzag < 64; zigzag++) map[ImageZigzag[zigzag]] = zigzag;
        return map;
    }
}
