// JPEG 熵解码快表沙盒（2026-11-22）。
//
// 上游事实（`--kernel jpeg-hufflen`）：Gradient 30.37% 的符号码长 >9（28.37% 是 16 位 ZRL），
// PhotoLike 6.76%，UiLow 2.52%，WhiteNoise 0.44%，TextLike 1.60%。
// 台账 R2 的「9 位快表覆盖 99%」是码字空间口径（1<<9 只命中 AC 表 14.2% 的码字）。
//
// 探针对照四档，全部按生产 DecodeMcu/DecodeBlock 逐行同构（含 Extend、ZigZag、反量化乘法、
// DC 预测器累积、每分量取自己的表快照），唯一差别是表实现与快表位宽：
//   生产档 = 生产的 JpegHuffmanTable（Core 程序集，FastBits=9 const）
//   沙盒档 = 同构的 VariableFastTable（bench 程序集，FastBits 可参数化）
// 生产档与沙盒档的差 = 跨程序集调用 + 表实现差异；沙盒 9 与 12 的差 = 纯位宽效应。
// 四档的符号数与校验和必须一致（不一致即报告）。
//
// 用法：--kernel jpeg-fasttable <JPEG 流路径>
using System.Diagnostics;
using ImgCs.Codecs.Jpeg;
using ImgCs.Core.Huffman;
using ImgCs.Core;

namespace ImgCs.Benchmarks;

internal static class JpegFastTableProbe
{
    public static int Run(string? streamPath)
    {
        if (streamPath is null || !File.Exists(streamPath))
        {
            Console.WriteLine("用法：--kernel jpeg-fasttable <JPEG 流路径>");
            return 1;
        }

        var bytes = File.ReadAllBytes(streamPath);
        if (!JpegParser.TryParse(bytes, out var file, out var error))
        {
            Console.WriteLine($"解析失败：{error}");
            return 1;
        }

        if (file.Scans.Count == 0) return 1;
        var scan = file.Scans[0];
        if (scan.SpectralStart > 0)
        {
            Console.WriteLine("渐进式 AC 段，本探针不覆盖");
            return 1;
        }

        var frame = file.Frame;
        var entropy = bytes.AsSpan(scan.EntropyStart, scan.EntropyEnd - scan.EntropyStart);
        Console.WriteLine(
            $"{Path.GetFileName(streamPath)} | 熵段 {entropy.Length:N0} B | MCU {frame.McuColumns}x{frame.McuRows} | "
            + $"分量 {scan.ComponentCount} | 重启间隔 {scan.RestartInterval}");

        var dcCodes = new List<(int Length, int Code, int Symbol)>[4];
        var acCodes = new List<(int Length, int Code, int Symbol)>[4];
        for (var i = 0; i < 4; i++)
        {
            dcCodes[i] = scan.DcTables[i]?.DumpCodes() ?? [];
            acCodes[i] = scan.AcTables[i]?.DumpCodes() ?? [];
        }

        // 生产档
        var prodReference = DecodeEntropyProd(entropy, scan, frame, scan.DcTables, scan.AcTables);
        var prodBest = BestProd(entropy, scan, frame);
        Console.WriteLine(
            $"  生产 9 位 | {prodBest,7:F2} ms | 符号 {prodReference.Symbols:N0} | "
            + $"{prodBest * 1e6 / prodReference.Symbols,5:F2} ns/符号 | 校验和 {prodReference.Sum:X16}");

        foreach (var fastBits in new[] { 9, 11, 12 })
        {
            var dcTables = dcCodes.Select(c => c.Count > 0 ? new VariableFastTable(c, fastBits) : null).ToArray();
            var acTables = acCodes.Select(c => c.Count > 0 ? new VariableFastTable(c, fastBits) : null).ToArray();

            var (symbols, sum) = DecodeEntropy(entropy, scan, frame, dcTables, acTables);
            var consistent = prodReference == (symbols, sum);
            var best = BestSandbox(entropy, scan, frame, dcTables, acTables);

            var tableBytes = (1 << fastBits) * 3;
            Console.WriteLine(
                $"  沙盒 {fastBits,2} 位 | {best,7:F2} ms | 符号 {symbols:N0} | {best * 1e6 / symbols,5:F2} ns/符号 | "
                + $"表 {tableBytes,6:N0} B | 序列一致 {consistent} | 校验和 {sum:X16}");
        }

        return 0;
    }

    private static double BestProd(ReadOnlySpan<byte> entropy, JpegScan scan, JpegFrame frame)
    {
        var best = double.MaxValue;
        for (var i = 0; i < 24; i++)
        {
            var watch = Stopwatch.StartNew();
            var result = DecodeEntropyProd(entropy, scan, frame, scan.DcTables, scan.AcTables);
            watch.Stop();
            if (i >= 18 && watch.Elapsed.TotalMilliseconds < best) best = watch.Elapsed.TotalMilliseconds;
            GC.KeepAlive(result);
        }

        return best;
    }

    private static double BestSandbox(
        ReadOnlySpan<byte> entropy,
        JpegScan scan,
        JpegFrame frame,
        VariableFastTable?[] dcTables,
        VariableFastTable?[] acTables)
    {
        var best = double.MaxValue;
        for (var i = 0; i < 24; i++)
        {
            var watch = Stopwatch.StartNew();
            var result = DecodeEntropy(entropy, scan, frame, dcTables, acTables);
            watch.Stop();
            if (i >= 18 && watch.Elapsed.TotalMilliseconds < best) best = watch.Elapsed.TotalMilliseconds;
            GC.KeepAlive(result);
        }

        return best;
    }

    internal static (long Symbols, ulong Sum) DecodeEntropy(
        ReadOnlySpan<byte> entropy,
        JpegScan scan,
        JpegFrame frame,
        VariableFastTable?[] dcTables,
        VariableFastTable?[] acTables,
        long[]? lengthHistogram = null)
    {
        var reader = new EntropyBitReader(entropy);
        var coefficients = new int[64];
        var dcPredictors = new int[scan.ComponentCount];
        long symbols = 0;
        ulong sum = 0;

        for (var mcuRow = 0; mcuRow < frame.McuRows; mcuRow++)
        {
            for (var mcuX = 0; mcuX < frame.McuColumns; mcuX++)
            {
                for (var c = 0; c < scan.ComponentCount; c++)
                {
                    var scanComponent = scan.Components[c];
                    var dc = dcTables[scanComponent.DcTableId];
                    var ac = acTables[scanComponent.AcTableId];
                    if (dc is null || ac is null) return (symbols, sum);

                    var quant = scan.QuantTables[scanComponent.ComponentQuantTableId];
                    var component = frame.Components[scanComponent.ComponentIndex];
                    for (var by = 0; by < component.VerticalSampling; by++)
                    {
                        for (var bx = 0; bx < component.HorizontalSampling; bx++)
                        {
                            if (!DecodeBlock(
                                    ref reader, dc, ac, quant, coefficients, ref dcPredictors[c],
                                    ref symbols, ref sum, lengthHistogram))
                            {
                                return (symbols, sum);
                            }
                        }
                    }
                }
            }
        }

        return (symbols, sum);
    }

    private static (long Symbols, ulong Sum) DecodeEntropyProd(
        ReadOnlySpan<byte> entropy,
        JpegScan scan,
        JpegFrame frame,
        JpegHuffmanTable?[] dcTables,
        JpegHuffmanTable?[] acTables)
    {
        var reader = new EntropyBitReader(entropy);
        var coefficients = new int[64];
        var dcPredictors = new int[scan.ComponentCount];
        long symbols = 0;
        ulong sum = 0;

        for (var mcuRow = 0; mcuRow < frame.McuRows; mcuRow++)
        {
            for (var mcuX = 0; mcuX < frame.McuColumns; mcuX++)
            {
                for (var c = 0; c < scan.ComponentCount; c++)
                {
                    var scanComponent = scan.Components[c];
                    var dc = dcTables[scanComponent.DcTableId];
                    var ac = acTables[scanComponent.AcTableId];
                    if (dc is null || ac is null) return (symbols, sum);

                    var quant = scan.QuantTables[scanComponent.ComponentQuantTableId];
                    var component = frame.Components[scanComponent.ComponentIndex];
                    for (var by = 0; by < component.VerticalSampling; by++)
                    {
                        for (var bx = 0; bx < component.HorizontalSampling; bx++)
                        {
                            if (!DecodeBlockProd(ref reader, dc, ac, quant, coefficients, ref dcPredictors[c], ref symbols, ref sum))
                            {
                                return (symbols, sum);
                            }
                        }
                    }
                }
            }
        }

        return (symbols, sum);
    }

    private static bool DecodeBlock(
        ref EntropyBitReader reader,
        VariableFastTable dcTable,
        VariableFastTable acTable,
        JpegQuantTable quant,
        Span<int> coefficients,
        ref int dcPredictor,
        ref long symbols,
        ref ulong sum,
        long[]? lengthHistogram)
    {
        coefficients.Clear();

        if (!dcTable.TryDecode(ref reader, out var dc, out var dcLength)) return false;
        if (dc > 11) return false;
        symbols++;
        sum = sum * 31 + (uint)dc;
        if (lengthHistogram is not null) lengthHistogram[dcLength]++;

        if (dc > 0)
        {
            if (!reader.TryReadBits(dc, out var dcBits)) return false;
            dcPredictor += Extend(dcBits, dc);
            sum = sum * 31 + (uint)dcBits;
        }

        coefficients[0] = dcPredictor * quant.Values[0];

        var k = 1;
        while (k < 64)
        {
            if (!acTable.TryDecode(ref reader, out var symbol, out var acLength)) return false;
            symbols++;
            sum = sum * 31 + (uint)symbol;
            if (lengthHistogram is not null) lengthHistogram[acLength]++;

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

            coefficients[ZigZag.ToNatural[k]] = Extend(bits, size) * quant.Values[k];
            sum = sum * 31 + (uint)bits;
            k++;
        }

        return true;
    }

    private static bool DecodeBlockProd(
        ref EntropyBitReader reader,
        JpegHuffmanTable dcTable,
        JpegHuffmanTable acTable,
        JpegQuantTable quant,
        Span<int> coefficients,
        ref int dcPredictor,
        ref long symbols,
        ref ulong sum)
    {
        coefficients.Clear();

        if (!dcTable.TryDecode(ref reader, out var dc)) return false;
        if (dc > 11) return false;
        symbols++;
        sum = sum * 31 + (uint)dc;

        if (dc > 0)
        {
            if (!reader.TryReadBits(dc, out var dcBits)) return false;
            dcPredictor += Extend(dcBits, dc);
            sum = sum * 31 + (uint)dcBits;
        }

        coefficients[0] = dcPredictor * quant.Values[0];

        var k = 1;
        while (k < 64)
        {
            if (!acTable.TryDecode(ref reader, out var symbol)) return false;
            symbols++;
            sum = sum * 31 + (uint)symbol;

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

            coefficients[ZigZag.ToNatural[k]] = Extend(bits, size) * quant.Values[k];
            sum = sum * 31 + (uint)bits;
            k++;
        }

        return true;
    }

    private static int Extend(int bits, int size)
    {
        var threshold = 1 << (size - 1);
        return bits >= threshold ? bits : bits - (1 << size) + 1;
    }
}

/// <summary>
/// 快表位宽可参数化的 Huffman 表，TryDecode 与生产 <see cref="JpegHuffmanTable"/> 逐行同构。
/// 由 DumpCodes 重建，不复制 TryCreate 的 BITS/HUFFVAL 解析逻辑。
/// </summary>
internal sealed class VariableFastTable
{
    private readonly int _fastBits;
    private readonly int[] _maxCode = new int[17];
    private readonly int[] _valuePointer = new int[17];
    private readonly int[] _minCode = new int[17];
    private readonly byte[] _values;
    private readonly short[] _fastSymbol;
    private readonly byte[] _fastLength;

    public VariableFastTable(List<(int Length, int Code, int Symbol)> codes, int fastBits)
    {
        _fastBits = fastBits;
        var fastSize = 1 << fastBits;
        _fastSymbol = new short[fastSize];
        _fastLength = new byte[fastSize];
        Array.Fill(_fastSymbol, (short)-1);

        var values = new List<byte>(codes.Count);
        for (var length = 1; length <= 16; length++)
        {
            var group = codes.Where(c => c.Length == length).OrderBy(c => c.Code).ToList();
            if (group.Count == 0)
            {
                _maxCode[length] = -1;
                continue;
            }

            _minCode[length] = group[0].Code;
            _maxCode[length] = group[^1].Code;
            _valuePointer[length] = values.Count;

            if (length <= fastBits)
            {
                var shift = fastBits - length;
                var span = 1 << shift;
                foreach (var (_, code, symbol) in group)
                {
                    var baseIndex = code << shift;
                    for (var m = 0; m < span; m++)
                    {
                        var index = baseIndex + m;
                        if (index < fastSize)
                        {
                            _fastSymbol[index] = (short)symbol;
                            _fastLength[index] = (byte)length;
                        }
                    }
                }
            }

            foreach (var (_, _, symbol) in group) values.Add((byte)symbol);
        }

        _values = values.ToArray();
    }

    public bool TryDecode(ref EntropyBitReader bits, out int symbol, out int consumedLength)
    {
        symbol = 0;
        consumedLength = 0;

        if (bits.TryPeekBits(_fastBits, out var look))
        {
            var fast = _fastSymbol[look];
            if (fast >= 0)
            {
                symbol = fast;
                consumedLength = _fastLength[look];
                bits.Consume(consumedLength);
                return true;
            }
        }

        var code = 0;
        for (var length = 1; length <= 16; length++)
        {
            if (!bits.TryReadBit(out var bit)) return false;
            code = (code << 1) | bit;

            var limit = _maxCode[length];
            if (limit >= 0 && code <= limit)
            {
                var index = _valuePointer[length] + (code - _minCode[length]);
                if ((uint)index >= (uint)_values.Length) return false;
                symbol = _values[index];
                consumedLength = length;
                return true;
            }
        }

        return false;
    }
}