// JPEG 编码的块级分片：亮度/色度采样、FDCT 量化、块码字收集与批量写位。
// 由 JpegEncoder.EncodeCore 调用；与主分片共享诊断字段与 ThreadStatic 缓冲。
using ImgCs.Codecs.Jpeg.Kernels;

namespace ImgCs.Codecs.Jpeg;

internal static partial class JpegEncoder
{
    private static void EncodeLuminanceBlock(ReadOnlySpan<byte> rgba, int stride, int width, int height, int x0, int y0, int[] block, byte[] quant, int[] scratch)
    {
        var trace = PhaseTrace;
        var sampleStart = trace ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;

        // 块完整落在图内时走无边界检查路径（绝大多数 MCU）
        if (x0 + 8 <= width && y0 + 8 <= height)
        {
            // 亮度采样已 SIMD 化：沙盒 1.85× 于逐像素标量（--kernel jpeg-sample）
            LumaSample.SampleBlockAuto(rgba[(y0 * stride + x0 * 4)..], stride, block);
            var dctStart = trace ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            ForwardDct.Transform(block, scratch, quant);
            if (trace)
            {
                _sampleTicks += dctStart - sampleStart;
                _dctTicks += System.Diagnostics.Stopwatch.GetTimestamp() - dctStart;
            }

            return;
        }

        for (var y = 0; y < 8; y++)
        {
            var sy = Math.Min(height - 1, y0 + y);
            var row = rgba.Slice(sy * stride, width * 4);
            for (var x = 0; x < 8; x++)
            {
                var sx = Math.Min(width - 1, x0 + x);
                var offset = sx * 4;
                var luma = (19595 * row[offset] + 38470 * row[offset + 1] + 7471 * row[offset + 2] + 32768) >> 16;
                block[y * 8 + x] = luma - 128;
            }
        }

        var tailDctStart = trace ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        ForwardDct.Transform(block, scratch, quant);
        if (trace)
        {
            _sampleTicks += tailDctStart - sampleStart;
            _dctTicks += System.Diagnostics.Stopwatch.GetTimestamp() - tailDctStart;
        }
    }

    /// <summary>4:2:0 的完整 MCU：一次装配 16×16 区域同时产 Cb 与 Cr（RGB 宽化共用），随后各自变换与量化。
    /// 与两次 <see cref="EncodeChromaBlock"/> 逐值等价；边界 MCU 或非 4:2:0 返回 false 交给原路径。</summary>
    private static bool TryEncodeChromaPair(
        ReadOnlySpan<byte> rgba, int stride, int width, int height, int mcuX, int mcuY,
        int[] cbBlock, int[] crBlock, byte[] quant, int[] scratch)
    {
        if (mcuX + 16 > width || mcuY + 16 > height) return false;

        var trace = PhaseTrace;
        var sampleStart = trace ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        ChromaSample.SampleBlockDualVector128(rgba[(mcuY * stride + mcuX * 4)..], stride, cbBlock, crBlock);
        var dctStart = trace ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        ForwardDct.Transform(cbBlock, scratch, quant);
        ForwardDct.Transform(crBlock, scratch, quant);
        if (trace)
        {
            _sampleTicks += dctStart - sampleStart;
            _dctTicks += System.Diagnostics.Stopwatch.GetTimestamp() - dctStart;
        }

        return true;
    }

    /// <summary>4:4:4 的完整 MCU：一次装载宽化同时产 Y/Cb/Cr 三块（JE-N1），随后各自 FDCT 与量化。
    /// 与 <see cref="EncodeLuminanceBlock"/> + <see cref="TryEncodeChromaPair444"/> 逐值等价。</summary>
    private static bool TryEncodeMcu444Triple(
        ReadOnlySpan<byte> rgba, int stride, int x0, int y0,
        int[] yBlock, int[] cbBlock, int[] crBlock, byte[] lumaQuant, byte[] chromaQuant, int[] scratch)
    {
        var trace = PhaseTrace;
        var sampleStart = trace ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        ChromaSample.SampleBlock444TripleVector256(rgba[(y0 * stride + x0 * 4)..], stride, yBlock, cbBlock, crBlock);
        var dctStart = trace ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        ForwardDct.Transform(yBlock, scratch, lumaQuant);
        ForwardDct.Transform(cbBlock, scratch, chromaQuant);
        ForwardDct.Transform(crBlock, scratch, chromaQuant);
        if (trace)
        {
            _sampleTicks += dctStart - sampleStart;
            _dctTicks += System.Diagnostics.Stopwatch.GetTimestamp() - dctStart;
        }

        return true;
    }

    /// <summary>4:4:4 的完整 MCU：一次装配 8×8 区域同时产 Cb 与 Cr（W-N25，RGB 装载与宽化共用），随后各自变换与量化。</summary>
    /// <remarks>与两次 <see cref="EncodeChromaBlock"/>（chroma 0/1）逐值等价；边界 MCU 或非 4:4:4 返回 false 交原路径。</remarks>
    private static bool TryEncodeChromaPair444(
        ReadOnlySpan<byte> rgba, int stride, int width, int height, int mcuX, int mcuY,
        int[] cbBlock, int[] crBlock, byte[] quant, int[] scratch)
    {
        if (mcuX + 8 > width || mcuY + 8 > height) return false;

        var trace = PhaseTrace;
        var sampleStart = trace ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        ChromaSample.SampleBlock444DualVector128(rgba[(mcuY * stride + mcuX * 4)..], stride, cbBlock, crBlock);
        var dctStart = trace ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        ForwardDct.Transform(cbBlock, scratch, quant);
        ForwardDct.Transform(crBlock, scratch, quant);
        if (trace)
        {
            _sampleTicks += dctStart - sampleStart;
            _dctTicks += System.Diagnostics.Stopwatch.GetTimestamp() - dctStart;
        }

        return true;
    }

    private static void EncodeChromaBlock(ReadOnlySpan<byte> rgba, int stride, int width, int height, int mcuX, int mcuY, int hMax, int vMax, int chroma, int[] block, byte[] quant, int[] scratch)
    {
        var chromaScaleX = hMax == 2 ? 2 : 1;
        var chromaScaleY = vMax == 2 ? 2 : 1;
        var samples = chromaScaleX * chromaScaleY;
        var trace = PhaseTrace;
        var sampleStart = trace ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;

        // 色度块覆盖区域完整落在图内时走无边界检查路径
        if (mcuX + 8 * chromaScaleX <= width && mcuY + 8 * chromaScaleY <= height)
        {
            if (chromaScaleX == 2 && chromaScaleY == 2)
            {
                // 2×2 降采样色度采样已 SIMD 化：沙盒 5.08× 于逐采样标量（--kernel jpeg-chroma）
                ChromaSample.SampleBlockVector128(rgba[(mcuY * stride + mcuX * 4)..], stride, block, chroma != 0);
            }
            else if (chromaScaleX == 1 && chromaScaleY == 1)
            {
                // 4:4:4 的 1×1 路径同样 SIMD 化（--kernel jpeg-chroma444）
                ChromaSample.SampleBlock444Vector128(rgba[(mcuY * stride + mcuX * 4)..], stride, block, chroma != 0);
            }
            else
            {
                for (var y = 0; y < 8; y++)
                {
                    var target = y * 8;
                    for (var x = 0; x < 8; x++)
                    {
                        var accum = 0;
                        var baseX = mcuX + x * chromaScaleX;
                        for (var dy = 0; dy < chromaScaleY; dy++)
                        {
                            var offset = (mcuY + y * chromaScaleY + dy) * stride + baseX * 4;
                            for (var dx = 0; dx < chromaScaleX; dx++)
                            {
                                var r = rgba[offset];
                                var g = rgba[offset + 1];
                                var b = rgba[offset + 2];
                                accum += chroma == 0
                                    ? (-11056 * r - 21712 * g + 32768 * b + 8421376) >> 16
                                    : (32768 * r - 27440 * g - 5328 * b + 8421376) >> 16;
                                offset += 4;
                            }
                        }

                        block[target + x] = accum / samples - 128;
                    }
                }
            }

            var fastDctStart = trace ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            ForwardDct.Transform(block, scratch, quant);
            if (trace)
            {
                _sampleTicks += fastDctStart - sampleStart;
                _dctTicks += System.Diagnostics.Stopwatch.GetTimestamp() - fastDctStart;
            }

            return;
        }

        for (var y = 0; y < 8; y++)
        {
            for (var x = 0; x < 8; x++)
            {
                // 对降采样后的像素取 2×2（或 1×1）块平均
                var accum = 0;
                var count = 0;
                for (var dy = 0; dy < chromaScaleY; dy++)
                {
                    for (var dx = 0; dx < chromaScaleX; dx++)
                    {
                        var sx = Math.Min(width - 1, mcuX + x * chromaScaleX + dx);
                        var sy = Math.Min(height - 1, mcuY + y * chromaScaleY + dy);
                        var offset = sy * stride + sx * 4;
                        var r = rgba[offset];
                        var g = rgba[offset + 1];
                        var b = rgba[offset + 2];
                        accum += chroma == 0
                            ? (-11056 * r - 21712 * g + 32768 * b + 8421376) >> 16
                            : (32768 * r - 27440 * g - 5328 * b + 8421376) >> 16;
                        count++;
                    }
                }

                block[y * 8 + x] = accum / count - 128;
            }
        }

        var chromaDctStart = trace ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        ForwardDct.Transform(block, scratch, quant);
        if (trace)
        {
            _sampleTicks += chromaDctStart - sampleStart;
            _dctTicks += System.Diagnostics.Stopwatch.GetTimestamp() - chromaDctStart;
        }
    }

    /// <summary>带分段归因的写位入口（PhaseTrace 关闭时直接转发，无额外开销）。</summary>
    private static void EncodeBlockTimed(ref JpegBitWriter writer, int[] block, HuffmanEncodeTable dcTable, HuffmanEncodeTable acTable, ref int dcPredictor)
    {
        if (!PhaseTrace)
        {
            EncodeBlock(ref writer, block, dcTable, acTable, ref dcPredictor);
            return;
        }

        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        EncodeBlock(ref writer, block, dcTable, acTable, ref dcPredictor);
        _huffmanTicks += System.Diagnostics.Stopwatch.GetTimestamp() - start;
    }

    /// <summary>
    /// 编码一个块：先收集本块全部码字（DC + AC + EOB），再交给 WriteBlock 批量落盘。
    /// 收集阶段无函数调用开销；落盘阶段 bits≥32 时一次写 4 字节（SWAR 查 0xFF）。
    /// 沙盒（--kernel jpeg-writebits，200 万符号）：9.8844 → 6.9986 ms（1.41×），产物长度一致。
    /// </summary>
    /// <summary>
    /// 编码一个块：先收集本块全部码字（DC + AC + EOB），再交给 WriteBlock 批量落盘。
    /// 收集阶段无函数调用开销；落盘阶段 bits≥32 时一次写 4 字节（SWAR 查 0xFF）。
    /// 汇编级简化（2026-11-29，JitDisasm 驱动）：block 与 Huffman 双表索引走 Unsafe.Add
    /// （ToNatural 值域 [0,63]、block.Length=64、符号 ≤255 表长 256，消每符号 bounds check）。
    /// 产物与原实现逐字节一致。注：[SkipLocalsInit] 需 /unsafe 编译选项，src 不开
    /// （src-no-unsafe-blocks 裁决），故 codes/lens 缓冲改 [ThreadStatic] 复用达到同一目的
    /// （K9 续）：消 localloc 每块 320 B 清零（汇编 6 条 zmm store）与两次栈探针。
    /// codes/lens 索引同步改 Unsafe.Add（count ≤ 64 由 T.81 块结构保证：DC 1 + AC ≤ 63，
    /// ZRL 与 EOB 计入后最坏 64）。单线程口径（C-13），ThreadStatic 每线程独立，
    /// 不同实例并发安全（NFR-05）。
    /// </summary>
    [ThreadStatic] private static int[]? _codeBuffer;
    [ThreadStatic] private static byte[]? _lenBuffer;

    private static void EncodeBlock(ref JpegBitWriter writer, int[] block, HuffmanEncodeTable dcTable, HuffmanEncodeTable acTable, ref int dcPredictor,
        long[]? dcCounts = null, long[]? acCounts = null, bool countOnly = false)
    {
        var codeBuffer = _codeBuffer ??= new int[64];
        var lenBuffer = _lenBuffer ??= new byte[64];

        if (ProfileSymbols) _symStart = System.Diagnostics.Stopwatch.GetTimestamp();

        ref var blockRef = ref System.Runtime.InteropServices.MemoryMarshal.GetArrayDataReference(block);
        ref var codesRef = ref System.Runtime.InteropServices.MemoryMarshal.GetArrayDataReference(codeBuffer);
        ref var lensRef = ref System.Runtime.InteropServices.MemoryMarshal.GetArrayDataReference(lenBuffer);
        // ZigZag 映射入口提一次 ref（汇编级简化 2026-11-30 ENC-N2）：原形态每符号
        // 一次 imm64 静态地址装载 + 索引 load；ReadOnlySpan 常量提出引用后循环内
        // 只剩 Unsafe.Add 索引 load。
        ref var zzRef = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(ZigZag.ToNatural);
        var count = 0;

        var dc = block[0];
        var diff = dc - dcPredictor;
        dcPredictor = dc;

        var dcCategory = EntropyCategory.Log2(diff);
        if (dcCounts is not null) dcCounts[dcCategory]++;
        var dcEntry = dcTable.EntryOf(dcCategory);
        var dcCode = (int)(dcEntry >> 16);
        var dcLength = (int)(dcEntry & 0xFFFF);
        if (dcCategory > 0)
        {
            var dcAmp = EncodeAmplitude(diff, dcCategory) & ((1 << dcCategory) - 1);
            System.Runtime.CompilerServices.Unsafe.Add(ref codesRef, count) = (dcCode << dcCategory) | dcAmp;
            System.Runtime.CompilerServices.Unsafe.Add(ref lensRef, count) = (byte)(dcLength + dcCategory);
        }
        else
        {
            System.Runtime.CompilerServices.Unsafe.Add(ref codesRef, count) = dcCode;
            System.Runtime.CompilerServices.Unsafe.Add(ref lensRef, count) = (byte)dcLength;
        }

        count++;

        var run = 0;
        if (ProfileSymbols) NonZeroScanCount += 63;
        for (var zigzag = 1; zigzag < 64; zigzag++)
        {
            var value = System.Runtime.CompilerServices.Unsafe.Add(ref blockRef, System.Runtime.CompilerServices.Unsafe.Add(ref zzRef, zigzag));
            if (value == 0)
            {
                run++;
                continue;
            }

            if (ProfileSymbols)
            {
                NonZeroCount++;
                if (run < 16) RunHistogram[run]++;
                else RunHistogram[16]++;
            }

            while (run > 15)
            {
                if (acCounts is not null) acCounts[0xF0]++;
                var zrl = acTable.EntryOf(0xF0);
                System.Runtime.CompilerServices.Unsafe.Add(ref codesRef, count) = (int)(zrl >> 16);
                System.Runtime.CompilerServices.Unsafe.Add(ref lensRef, count) = (byte)(zrl & 0xFFFF);
                count++;
                run -= 16;
            }

            var size = EntropyCategory.Log2(value);
            var symbol = (run << 4) | size;
            if (acCounts is not null) acCounts[symbol]++;
            var amp = EncodeAmplitude(value, size) & ((1 << size) - 1);
            var entry = acTable.EntryOf(symbol);
            System.Runtime.CompilerServices.Unsafe.Add(ref codesRef, count) = ((int)(entry >> 16) << size) | amp;
            System.Runtime.CompilerServices.Unsafe.Add(ref lensRef, count) = (byte)((entry & 0xFFFF) + size);
            count++;
            run = 0;
        }

        // 只有尾部还有零时才需要 EOB；末系数非零时写 EOB 会污染后续块
        if (run > 0)
        {
            if (acCounts is not null) acCounts[0]++;
            var eob = acTable.EntryOf(0);
            System.Runtime.CompilerServices.Unsafe.Add(ref codesRef, count) = (int)(eob >> 16);
            System.Runtime.CompilerServices.Unsafe.Add(ref lensRef, count) = (byte)(eob & 0xFFFF);
            count++;
        }

        // 诊断细分：符号生成段（zigzag 扫描 + Log2 + 查表拼接）与位写段分开计时，
        // 用于熵段内部构成取证（PhaseTrace 式开关，生产零开销）。
        if (ProfileSymbols) SymbolTicks += System.Diagnostics.Stopwatch.GetTimestamp() - _symStart;

        if (!countOnly) writer.WriteBlock(codeBuffer, lenBuffer, count);
    }
}
