// JPEG 块稀疏度取证（2026-11-25）。
//
// 问题：FastIdct 对每个 8×8 块都做两趟完整变换（8 列 + 8 行，每趟约 10 次乘加链），
// 但熵解码出来的块常常只有 DC（AC 全零）。这类块的逆变换结果恒为常量 DC/8+128，
// 可直接填充 8 行而跳过变换。本探针先量占比，占比低则不值得做。
//
// 用法：--kernel jpeg-sparsity <JPEG 流路径>...
using ImgCs.Codecs.Jpeg;
using ImgCs.Core;
using ImgCs.Core.Huffman;

namespace ImgCs.Benchmarks;

internal static class JpegSparsityProbe
{
    public static int Run(string? streamPath)
    {
        if (streamPath is null || !File.Exists(streamPath))
        {
            Console.WriteLine("用法：--kernel jpeg-sparsity <JPEG 流路径>");
            return 1;
        }

        var bytes = File.ReadAllBytes(streamPath);
        if (!JpegParser.TryParse(bytes, out var file, out var error))
        {
            Console.WriteLine($"解析失败：{error}");
            return 1;
        }

        var scan = file.Scans[0];
        var frame = file.Frame;
        Console.WriteLine(
            $"{Path.GetFileName(streamPath)} | {frame.Width}x{frame.Height} | 分量 {frame.ComponentCount} | "
            + $"restart 间隔 {scan.RestartInterval} | 渐进 {frame.Progressive}");

        // 统计每分量：块数、DC-only 块数、AC 非零个数的分档
        var blocks = new long[4];
        var dcOnly = new long[4];
        var buckets = new long[4, 5]; // 0: DC-only, 1: 1-2, 2: 3-8, 3: 9-16, 4: >16
        var maxK = new long[4];

        var reader = new EntropyBitReader(bytes.AsSpan(scan.EntropyStart, scan.EntropyEnd - scan.EntropyStart));
        var dcPredictors = new int[frame.ComponentCount];
        var mcuIndex = 0;
        for (var mcuRow = 0; mcuRow < frame.McuRows; mcuRow++)
        {
            for (var mcuX = 0; mcuX < frame.McuColumns; mcuX++)
            {
                if (scan.RestartInterval > 0 && mcuIndex > 0 && mcuIndex % scan.RestartInterval == 0)
                {
                    // restart 标记：对齐到字节并跳过 FF D0-D7
                    var pos = reader.AlignToByteAndGetPosition();
                    var entropy = bytes.AsSpan(scan.EntropyStart, scan.EntropyEnd - scan.EntropyStart);
                    if (pos + 1 >= entropy.Length) { Console.WriteLine("restart 越界"); return 1; }
                    reader = new EntropyBitReader(entropy[(pos + 2)..]);
                    Array.Clear(dcPredictors);
                }

                for (var c = 0; c < frame.ComponentCount; c++)
                {
                    var component = frame.Components[c];
                    var dcTable = scan.DcTables[component.DcTableId]!;
                    var acTable = scan.AcTables[component.AcTableId]!;
                    for (var by = 0; by < component.VerticalSampling; by++)
                    {
                        for (var bx = 0; bx < component.HorizontalSampling; bx++)
                        {
                            if (!dcTable.TryDecode(ref reader, out var dcSymbol) || dcSymbol > 11) { Console.WriteLine($"MCU {mcuIndex} DC 解码失败"); return 1; }
                            if (dcSymbol > 0 && !reader.TryReadBits(dcSymbol, out _)) { Console.WriteLine("DC 位越界"); return 1; }
                            dcPredictors[c] += 0;

                            var nonzero = 0;
                            var last = 0;
                            var k = 1;
                            var ok = true;
                            while (k < 64)
                            {
                                if (!acTable.TryDecode(ref reader, out var symbol)) { ok = false; break; }
                                var run = symbol >> 4;
                                var size = symbol & 0x0F;
                                if (size == 0)
                                {
                                    if (run == 15) { k += 16; continue; }
                                    break;
                                }

                                k += run;
                                if (k > 63) { ok = false; break; }
                                if (!reader.TryReadBits(size, out _)) { ok = false; break; }
                                nonzero++;
                                last = k;
                                k++;
                            }

                            if (!ok) { Console.WriteLine($"MCU {mcuIndex} AC 解码失败"); return 1; }

                            blocks[c]++;
                            if (nonzero == 0) dcOnly[c]++;
                            var bucket = nonzero == 0 ? 0 : nonzero <= 2 ? 1 : nonzero <= 8 ? 2 : nonzero <= 16 ? 3 : 4;
                            buckets[c, bucket]++;
                            if (last > maxK[c]) maxK[c] = last;
                        }
                    }
                }

                mcuIndex++;
            }
        }

        long totalBlocks = 0, totalDcOnly = 0;
        for (var c = 0; c < frame.ComponentCount; c++)
        {
            totalBlocks += blocks[c];
            totalDcOnly += dcOnly[c];
            var name = c == 0 ? "Y " : c == 1 ? "Cb" : "Cr";
            Console.WriteLine(
                $"  {name}: 块 {blocks[c]:N0} | DC-only {dcOnly[c]:N0}（{Pct(dcOnly[c], blocks[c]):F1}%） | "
                + $"AC 1-2 {Pct(buckets[c, 1], blocks[c]):F1}% | 3-8 {Pct(buckets[c, 2], blocks[c]):F1}% | "
                + $"9-16 {Pct(buckets[c, 3], blocks[c]):F1}% | >16 {Pct(buckets[c, 4], blocks[c]):F1}% | 最大 zigzag 位置 {maxK[c]}");
        }

        Console.WriteLine($"  合计: 块 {totalBlocks:N0} | DC-only {totalDcOnly:N0}（{Pct(totalDcOnly, totalBlocks):F2}%）");
        return 0;
    }

    private static double Pct(long part, long whole) => whole == 0 ? 0 : 100.0 * part / whole;
}
