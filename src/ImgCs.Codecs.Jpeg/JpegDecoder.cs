// JPEG 解码入口（T-M1-07 基线，T-M1-08 渐进式）。解析（JpegParser）→ 熵解码 → 反量化与 IDCT → 上采样与色彩。
using System.Buffers;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using ImgCs.Codecs.Jpeg.Kernels;
using ImgCs.Core;
using ImgCs.Core.Huffman;
using ImgCs.Primitives.Memory;

namespace ImgCs.Codecs.Jpeg;

internal static class JpegCodec
{
    public static bool TryDecode(in DecodeRequest request, out DecodeResult result)
    {
        var timing = Diagnostics.Timing;
        var parseWatch = timing ? System.Diagnostics.Stopwatch.StartNew() : null;
        if (!JpegParser.TryParse(request.Input, out var file, out var error))
        {
            result = DecodeResult.Failure(error);
            return false;
        }
        parseWatch?.Stop();

        var frame = file.Frame;

        // DCT 缩放（ADR-019/020）：ScaleDenom ∈ {2,4,8} 只解每块左上 N×N 系数。
        if (request.Options.ScaleDenom > 1)
        {
            var scaleDenom = request.Options.ScaleDenom;
            if (!JpegScaledDecoder.IsSupported(frame))
            {
                result = DecodeResult.Failure(DecodeError.UnsupportedFeature);
                return false;
            }

            var (scaledWidth, scaledHeight) = JpegScaledDecoder.GetScaledSize(frame, scaleDenom);
            var scaledInfo = new ImageInfo(ImageFormat.Jpeg, scaledWidth, scaledHeight, bitsPerChannel: 8, hasAlpha: false, isInterlaced: frame.Progressive);
            if (!request.TryPrepare(scaledInfo, out var scaledDestination, out var scaledAllocated, out error))
            {
                result = DecodeResult.Failure(error);
                return false;
            }

            if (request.Mode == DecodeMode.InfoOnly)
            {
                result = new DecodeResult(scaledInfo, DecodeError.None, scaledAllocated);
                return true;
            }

            var scaledDecoded = JpegScaledDecoder.TryDecode(
                file, request.Input, scaledDestination.Pixels, scaledDestination.Stride, scaleDenom, out error);
            result = scaledDecoded ? new DecodeResult(scaledInfo, DecodeError.None, scaledAllocated) : DecodeResult.Failure(error);
            return scaledDecoded;
        }

        var info = new ImageInfo(ImageFormat.Jpeg, frame.Width, frame.Height, bitsPerChannel: 8, hasAlpha: false, isInterlaced: frame.Progressive);
        if (!request.TryPrepare(info, out var destination, out var allocatedRgba, out error))
        {
            result = DecodeResult.Failure(error);
            return false;
        }

        if (request.Mode == DecodeMode.InfoOnly)
        {
            result = new DecodeResult(info, DecodeError.None, allocatedRgba);
            return true;
        }

        var decoded = frame.Progressive
            ? JpegProgressiveDecoder.TryDecode(file, request.Input, destination.Pixels, destination.Stride, out error)
            : JpegBaselineDecoder.TryDecode(file, request.Input, destination.Pixels, destination.Stride, out error);
        if (timing)
        {
            var phases = JpegBaselineDecoder.LastPhaseMs;
            JpegBaselineDecoder.LastPhaseMs = (parseWatch!.Elapsed.TotalMilliseconds, phases.EntropyMs, phases.TransformMs, phases.WriteMs);
        }

        result = decoded ? new DecodeResult(info, DecodeError.None, allocatedRgba) : DecodeResult.Failure(error);
        return decoded;
    }

    // 编码入口转发：与其余 8 格式「XxxCodec 统一入口」形态对齐（编码实现留在 JpegEncoder）。
    internal static int GetMaxEncodedSize(int width, int height) => JpegEncoder.GetMaxEncodedSize(width, height);

    public static bool TryEncode(in EncodeRequest<JpegEncodeOptions> request, out EncodeResult result)
    {
        if (!request.TryPrepare(out var error))
        {
            result = EncodeResult.Failure(error);
            return false;
        }

        var encoded = JpegEncoder.EncodeCore(in request, out var bytesWritten, out error);
        result = new EncodeResult(bytesWritten, error);
        return encoded;
    }
}

/// <summary>Zigzag 顺序到自然顺序的映射（T.81 Figure A.6）。</summary>
internal static class ZigZag
{
    /// <summary>
    /// zigzag 序 → natural 序索引。ReadOnlySpan 常量形态（2026-11-29 优化）：
    /// JIT 把属性体内的集合表达式折叠为 RVA 静态数据，索引访问编译期化为立即数，
    /// 消掉 byte[] 的运行时 load（热路径每符号一次）。调用方形态不变（ToNatural[i]）。
    /// AggressiveInlining（同日，汇编级简化）：JitDisasm 显示 getter 未内联，progressive
    /// 精修段每符号一次 call。
    /// </summary>
    public static ReadOnlySpan<byte> ToNatural
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get =>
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
    /// <summary>解码各段耗时（诊断用）：解析 / 熵解码 / 反量化与 IDCT / 行写出（含上采样与色彩转换）。</summary>
    internal static (double ParseMs, double EntropyMs, double TransformMs, double WriteMs) LastPhaseMs;

    /// <summary>诊断：熵段子拆分开关（恒 false；开启后每符号插桩，仅供 --kernel jpeg-entropy-split 归因用）。</summary>
    internal static bool ProfileEntropy;

    /// <summary>诊断：熵段子拆分累计（ms）：块清零 / DC / AC 查表链 / 幅度位读 / 其余（Extend + zigzag + 反量化 + 写系数）。</summary>
    internal static (double ClearMs, double DcMs, double TableMs, double ReaderMs, double RestMs) LastEntropySplit;

    public static bool TryDecode(JpegFile file, ReadOnlySpan<byte> data, Span<byte> destination, int stride, out DecodeError error)
    {
        error = DecodeError.None;
        var timing = Diagnostics.Timing;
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
        // 变换暂存走栈（2 KB，远低于默认栈预算）：原 new int[512] 是每次解码的固定分配
        // （ADR-003 检查方式第 1 条）。
        Span<int> scratch = stackalloc int[512];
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

            long entropyTicks = 0;
            long transformTicks = 0;
            long writeTicks = 0;
            for (var mcuRow = 0; mcuRow < frame.McuRows; mcuRow++)
            {
                var entropyStart = timing ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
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

                var transformStart = timing ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
                if (timing) entropyTicks += transformStart - entropyStart;
                _ = mcuSinceRestart;
                TransformMcuRow(frame, planes, mcuRow, scratch);

                var writeStart = timing ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
                if (timing) transformTicks += writeStart - transformStart;
                if (mcuRow >= 1)
                {
                    writer.WriteRows(mcuRow - 1, destination, stride);
                    writer.SaveLastRow(mcuRow - 1);
                }

                if (timing) writeTicks += System.Diagnostics.Stopwatch.GetTimestamp() - writeStart;
            }

            if (frame.McuRows >= 1)
            {
                var tailStart = timing ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
                writer.WriteRows(frame.McuRows - 1, destination, stride);
                if (timing) writeTicks += System.Diagnostics.Stopwatch.GetTimestamp() - tailStart;
            }

            if (timing)
            {
                var frequency = System.Diagnostics.Stopwatch.Frequency;
                LastPhaseMs = (
                    0,
                    entropyTicks * 1000.0 / frequency,
                    transformTicks * 1000.0 / frequency,
                    writeTicks * 1000.0 / frequency);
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

    /// <summary>
    /// 供 1/8 缩放解码使用的块解码（ADR-019）：与 <see cref="DecodeBlock"/> 同一熵解码逻辑，
    /// 只是暴露为 internal 并复用调用方的系数缓冲。AC 系数必须被完整消费以维持熵流同步。
    /// </summary>
    internal static bool DecodeBlockForScale(
        ref EntropyBitReader reader,
        JpegHuffmanTable dcTable,
        JpegHuffmanTable acTable,
        JpegQuantTable quant,
        Span<int> coefficients,
        ref int dcPredictor) =>
        DecodeBlock(ref reader, dcTable, acTable, quant, coefficients, ref dcPredictor);

    /// <summary>供 1/8 缩放解码使用的重启处理（ADR-019）。</summary>
    internal static bool RestartForScale(
        ref EntropyBitReader reader,
        ref ReadOnlySpan<byte> entropy,
        int[] dcPredictors,
        out DecodeError error) =>
        Restart(ref reader, ref entropy, dcPredictors, out error);

    private static bool DecodeBlock(
        ref EntropyBitReader reader,
        JpegHuffmanTable dcTable,
        JpegHuffmanTable acTable,
        JpegQuantTable quant,
        Span<int> coefficients,
        ref int dcPredictor)
    {
        var prof = ProfileEntropy;
        var stamp = prof ? Stopwatch.GetTimestamp() : 0L;
        coefficients.Clear();
        if (prof) { LastEntropySplit.ClearMs += Tick(stamp); stamp = Stopwatch.GetTimestamp(); }

        if (!dcTable.TryDecode(ref reader, out var dcSymbol) || dcSymbol > 11) return false;
        if (dcSymbol > 0)
        {
            if (!reader.TryReadBits(dcSymbol, out var dcBits)) return false;
            dcPredictor += Extend(dcBits, dcSymbol);
        }

        if (prof) { LastEntropySplit.DcMs += Tick(stamp); stamp = Stopwatch.GetTimestamp(); }
        coefficients[0] = dcPredictor * quant.Values[0];

        if (JpegHuffmanTable.AcInlineEnabled)
        {
            return DecodeAcInline(ref reader, acTable, quant, coefficients);
        }

        for (var k = 1; k < 64;)
        {
            if (!acTable.TryDecode(ref reader, out var symbol)) return false;
            if (prof) { LastEntropySplit.TableMs += Tick(stamp); stamp = Stopwatch.GetTimestamp(); }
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
            if (prof) { LastEntropySplit.ReaderMs += Tick(stamp); stamp = Stopwatch.GetTimestamp(); }

            var value = Extend(bits, size);
            coefficients[ZigZag.ToNatural[k]] = value * quant.Values[k];
            k++;
            if (prof) { LastEntropySplit.RestMs += Tick(stamp); stamp = Stopwatch.GetTimestamp(); }
        }

        return true;
    }

    /// <summary>
    /// 寄存器驻留 AC 解码（候选，<see cref="JpegHuffmanTable.AcInlineEnabled"/> 门控）：把位读取器的缓冲与
    /// 位计数提升为局部变量，在整个系数循环里驻留寄存器，消除每次符号/振幅读取跨越 ref-struct 调用边界的
    /// spill/reload。快表未命中 ⟹ 码长 ≥10，慢路径从长度 10 起（以已窥视的 9 位作初值），与现实现从长度 1
    /// 起等价（现现在 L&lt;10 时 code&gt;max[L] 本就不匹配）。段尾或标记处回退原 reader 循环。
    /// </summary>
    private static bool DecodeAcInline(
        ref EntropyBitReader reader,
        JpegHuffmanTable acTable,
        JpegQuantTable quant,
        Span<int> coefficients)
    {
        var fast = acTable.FastTable;
        var bounds = acTable.BoundsTable;
        var values = acTable.ValuesTable;
        var natural = ZigZag.ToNatural;
        var qvals = quant.Values;

        ulong buffer = reader.Buffer;
        var bitCount = reader.BitCount;
        var k = 1;

        // 汇编级简化（2026-11-29，JitDisasm 驱动）：表与系数索引走 Unsafe.Add——
        // fast 索引 look ∈ [0,512)、bounds 索引 ≤50、values 已有显式越界检查保留、
        // natural 值域 [0,63]（quant.Values 与 coefficients 均 64 长），消每符号 bounds check。
        ref var fastRef = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(fast);
        ref var boundsRef = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(bounds);
        ref var valuesRef = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(values);
        ref var naturalRef = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(natural);
        ref var qvalsRef = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(qvals);
        ref var coeffRef = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(coefficients);

        while (k < 64)
        {
            // 一次系数最多 16 位码长 + 10 位振幅，确保 26 位覆盖整次系数，避免系数内 refill
            if (bitCount < 26)
            {
                reader.Restore(buffer, bitCount);
                if (!reader.EnsureBits(26))
                {
                    return DecodeAcTail(ref reader, acTable, quant, coefficients, k);
                }
                buffer = reader.Buffer;
                bitCount = reader.BitCount;
            }

            var look = (int)(buffer >> (64 - JpegHuffmanTable.FastBits));
            var entry = System.Runtime.CompilerServices.Unsafe.Add(ref fastRef, look);
            int symbol = 0;
            int codeLen = 0;
            if (entry != 0)
            {
                symbol = entry >> 8;
                codeLen = entry & 0xFF;
            }
            else
            {
                var code = look;
                var matched = false;
                for (var len = JpegHuffmanTable.FastBits + 1; len <= 16; len++)
                {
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
                break;
            }

            k += run;
            if (k > 63)
            {
                reader.Restore(buffer, bitCount);
                return false;
            }

            // 防御：正常流 26 位已覆盖码 + 振幅；异常大 size 时补一次
            if (bitCount < size)
            {
                reader.Restore(buffer, bitCount);
                if (!reader.EnsureBits(size))
                {
                    reader.Restore(buffer, bitCount);
                    return false;
                }
                buffer = reader.Buffer;
                bitCount = reader.BitCount;
            }
            var amp = (int)((buffer >> (64 - size)) & ((1UL << size) - 1));
            buffer <<= size;
            bitCount -= size;

            // natural[k] ∈ [0,63]（coefficients 每块 64 项）；qvals 按 zigzag 索引 k（量化表 64 项）
            var nat = System.Runtime.CompilerServices.Unsafe.Add(ref naturalRef, k);
            System.Runtime.CompilerServices.Unsafe.Add(ref coeffRef, nat) =
                Extend(amp, size) * System.Runtime.CompilerServices.Unsafe.Add(ref qvalsRef, k);
            k++;
        }

        reader.Restore(buffer, bitCount);
        return true;
    }

    /// <summary>寄存器驻留 AC 解码的段尾回退：从系数 k 起用原 reader 循环（语义等价现实现）。</summary>
    private static bool DecodeAcTail(
        ref EntropyBitReader reader,
        JpegHuffmanTable acTable,
        JpegQuantTable quant,
        Span<int> coefficients,
        int k)
    {
        for (; k < 64;)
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
                break;
            }
            k += run;
            if (k > 63) return false;
            if (!reader.TryReadBits(size, out var bits)) return false;
            coefficients[ZigZag.ToNatural[k]] = Extend(bits, size) * quant.Values[k];
            k++;
        }
        return true;
    }

    /// <summary>诊断：把计时戳差转成 ms（仅 <see cref="ProfileEntropy"/> 为 true 时调用）。</summary>
    private static double Tick(long start) => (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;

    private static int Extend(int bits, int size)
    {
        // 无分支符号扩展：sign = 振幅最高位（0/1）；sign=1 时 result=bits，sign=0 时 result=bits-(2^size-1)。
        // 原条件式在随机符号语料（WhiteNoise/UiLow）上分支不可预测、误惩罚约 7.5 周期/系数，无分支版
        // 在 baseline/444 判定语料整链快 31-47%（BL-116，A/B 产物逐字节一致）。
        var s = bits >> (size - 1);
        return bits - ((s - 1) & ((1 << size) - 1));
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

    private static void TransformMcuRow(JpegFrame frame, ComponentPlane[] planes, int mcuRow, Span<int> scratch)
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

                // 快速整数 IDCT（Loeffler）：沙盒 2.12× 于 Vector256 矩阵批处理（--kernel idct-fast），
                // 精度经 DC-only 恒等式与浮点参考 ≤3 LSB 验证后接入生产路径。
                // 8 列并行向量版（--kernel idct-vec，逐字节一致、段级 1.72×）在 AVX2 下替代标量版。
                for (var block = 0; block < plane.BlocksWide; block++)
                {
                    var coefficients = plane.Coefficients.AsSpan((sourceBase + block) * 64, 64);
                    var destination = destinationOffset + block * 8;
                    if (IdctVector.IsSupported)
                    {
                        IdctVector.Transform(coefficients, strip, destination, plane.StripStride);
                    }
                    else
                    {
                        FastIdct.Transform(coefficients, scratch, strip, destination, plane.StripStride);
                    }
                }
            }
        }
    }
}
