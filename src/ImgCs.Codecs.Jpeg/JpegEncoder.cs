// JPEG 编码（基线、标准 Huffman 表、4:2:0/4:4:4/灰度）：T.81 Annex K 表 + 整数 FDCT + 两段式输出。
using ImgCs.Codecs.Jpeg.Kernels;
using ImgCs.Core;
using ImgCs.Primitives.Memory;

namespace ImgCs.Codecs.Jpeg;

internal static class JpegEncoder
{
    /// <summary>分段归因开关：只在诊断入口打开，生产路径保持 false（零计时开销）。</summary>
    internal static bool PhaseTrace;

    /// <summary>编码分段归因（诊断用）：色彩采样 / FDCT 与量化 / Huffman 写位 / 总耗时。</summary>
    internal static (double SampleMs, double DctMs, double HuffmanMs, double TotalMs) EncodePhaseMs;

    private static long _sampleTicks;
    private static long _dctTicks;
    private static long _huffmanTicks;
    // T.81 Annex K.1 量化表（自然顺序，行优先）
    private static readonly byte[] LuminanceQuantZigZag =
    [
        16, 11, 10, 16, 24, 40, 51, 61,
        12, 12, 14, 19, 26, 58, 60, 55,
        14, 13, 16, 24, 40, 57, 69, 56,
        14, 17, 22, 29, 51, 87, 80, 62,
        18, 22, 37, 56, 68, 109, 103, 77,
        24, 35, 55, 64, 81, 104, 113, 92,
        49, 64, 78, 87, 103, 121, 120, 101,
        72, 92, 95, 98, 112, 100, 103, 99,
    ];

    private static readonly byte[] ChrominanceQuantZigZag =
    [
        17, 18, 24, 47, 99, 99, 99, 99,
        18, 21, 26, 66, 99, 99, 99, 99,
        24, 26, 56, 99, 99, 99, 99, 99,
        47, 66, 99, 99, 99, 99, 99, 99,
        99, 99, 99, 99, 99, 99, 99, 99,
        99, 99, 99, 99, 99, 99, 99, 99,
        99, 99, 99, 99, 99, 99, 99, 99,
        99, 99, 99, 99, 99, 99, 99, 99,
    ];

    public static int GetMaxEncodedSize(int width, int height) => 1024 + (width * height * 6) + height * 8;

    internal static bool EncodeCore(in EncodeRequest<JpegEncodeOptions> request, out int bytesWritten, out EncodeError error)
    {
        bytesWritten = 0;
        error = EncodeError.None;
        var rgba = request.Source.Pixels;
        var width = request.Source.Width;
        var height = request.Source.Height;
        var stride = request.Source.Stride;
        var options = request.Options;
        var destination = request.Destination;

        if (options.Quality is < 1 or > 100)
        {
            error = EncodeError.InvalidArgument;
            return false;
        }

        if (options.Sampling is JpegSampling.Ycbcr422)
        {
            error = EncodeError.UnsupportedFeature; // 首版编码只做 4:2:0、4:4:4 与灰度
            return false;
        }

        var gray = options.Sampling == JpegSampling.Grayscale;
        var componentCount = gray ? 1 : 3;
        var hMax = options.Sampling == JpegSampling.Ycbcr444 ? 1 : 2;
        var vMax = options.Sampling == JpegSampling.Ycbcr444 ? 1 : 2; // 灰度也按 1x1
        if (gray)
        {
            hMax = 1;
            vMax = 1;
        }

        var bound = GetMaxEncodedSize(width, height);
        // 调用方缓冲达到上界（常态）时直接写目标缓冲：零临时缓冲、零整产物拷贝、零池常驻。
        // 不足上界时（两段式容量查询）用池缓冲编码，最终按实际 position 判容量并返回 BufferTooSmall。
        var direct = destination.Length >= bound;
        var rented = direct ? null : BufferPool.Rent(bound);
        Span<byte> buffer = direct ? destination : rented.AsSpan();
        var position = 0;

        // SOI + APP0（JFIF）
        WriteMarker(buffer, ref position, 0xD8);
        WriteMarker(buffer, ref position, 0xE0);
        WriteUInt16BigEndian(buffer, ref position, 16);
        buffer[position++] = (byte)'J';
        buffer[position++] = (byte)'F';
        buffer[position++] = (byte)'I';
        buffer[position++] = (byte)'F';
        buffer[position++] = 0;
        buffer[position++] = 1;
        buffer[position++] = 1;
        buffer[position++] = 0;
        WriteUInt16BigEndian(buffer, ref position, 72);
        WriteUInt16BigEndian(buffer, ref position, 72);
        buffer[position++] = 0;
        buffer[position++] = 0;

        var luminanceQuant = ToZigZagOrder(ScaleQuantTable(LuminanceQuantZigZag, options.Quality));
        var chrominanceQuant = ToZigZagOrder(ScaleQuantTable(ChrominanceQuantZigZag, options.Quality));

        // DQT
        WriteMarker(buffer, ref position, 0xDB);
        WriteUInt16BigEndian(buffer, ref position, (ushort)(2 + (gray ? 65 : 130)));
        buffer[position++] = 0x00;
        foreach (var value in luminanceQuant) buffer[position++] = value;
        if (!gray)
        {
            buffer[position++] = 0x01;
            foreach (var value in chrominanceQuant) buffer[position++] = value;
        }

        // SOF0
        WriteMarker(buffer, ref position, 0xC0);
        WriteUInt16BigEndian(buffer, ref position, (ushort)(8 + componentCount * 3));
        buffer[position++] = 8;
        WriteUInt16BigEndian(buffer, ref position, (ushort)height);
        WriteUInt16BigEndian(buffer, ref position, (ushort)width);
        buffer[position++] = (byte)componentCount;
        for (var c = 0; c < componentCount; c++)
        {
            buffer[position++] = (byte)(c + 1);
            buffer[position++] = (byte)(c == 0 ? hMax << 4 | vMax : 0x11);
            buffer[position++] = (byte)(c == 0 ? 0 : 1);
        }

        // DHT（Annex K 标准表）
        WriteMarker(buffer, ref position, 0xC4);
        var dhtLength = 2 + 17 + StandardDcLuminanceValues.Length + 17 + StandardAcLuminanceValues.Length;
        if (!gray) dhtLength += 17 + StandardDcChrominanceValues.Length + 17 + StandardAcChrominanceValues.Length;
        WriteUInt16BigEndian(buffer, ref position, (ushort)dhtLength);
        WriteHuffmanTable(buffer, ref position, 0x00, StandardDcLuminanceCounts, StandardDcLuminanceValues);
        WriteHuffmanTable(buffer, ref position, 0x10, StandardAcLuminanceCounts, StandardAcLuminanceValues);
        if (!gray)
        {
            WriteHuffmanTable(buffer, ref position, 0x01, StandardDcChrominanceCounts, StandardDcChrominanceValues);
            WriteHuffmanTable(buffer, ref position, 0x11, StandardAcChrominanceCounts, StandardAcChrominanceValues);
        }

        // SOS
        WriteMarker(buffer, ref position, 0xDA);
        WriteUInt16BigEndian(buffer, ref position, (ushort)(6 + componentCount * 2));
        buffer[position++] = (byte)componentCount;
        for (var c = 0; c < componentCount; c++)
        {
            buffer[position++] = (byte)(c + 1);
            buffer[position++] = (byte)(c == 0 ? 0x00 : 0x11);
        }

        buffer[position++] = 0;
        buffer[position++] = 63;
        buffer[position++] = 0;

        // 熵编码
        var bitWriter = new JpegBitWriter(buffer, position);
        var dcPredictors = new int[componentCount];
        var luminanceDc = HuffmanEncodeTable.Build(StandardDcLuminanceCounts, StandardDcLuminanceValues);
        var luminanceAc = HuffmanEncodeTable.Build(StandardAcLuminanceCounts, StandardAcLuminanceValues);
        var chrominanceDc = gray ? luminanceDc : HuffmanEncodeTable.Build(StandardDcChrominanceCounts, StandardDcChrominanceValues);
        var chrominanceAc = gray ? luminanceAc : HuffmanEncodeTable.Build(StandardAcChrominanceCounts, StandardAcChrominanceValues);

        var mcuWidth = hMax * 8;
        var mcuHeight = vMax * 8;
        var mcuColumns = (width + mcuWidth - 1) / mcuWidth;
        var mcuRows = (height + mcuHeight - 1) / mcuHeight;

        var yBlock = new int[64];
        var cbBlock = new int[64];
        var crBlock = new int[64];
        var scratch = new int[128];
        var traceEncode = PhaseTrace;
        var encodeStart = traceEncode ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;

        for (var mcuRow = 0; mcuRow < mcuRows; mcuRow++)
        {
            for (var mcuX = 0; mcuX < mcuColumns; mcuX++)
            {
                if (gray)
                {
                    EncodeLuminanceBlock(rgba, stride, width, height, mcuX * 8, mcuRow * 8, yBlock, luminanceQuant, scratch);
                    EncodeBlockTimed(ref bitWriter, yBlock, luminanceDc, luminanceAc, ref dcPredictors[0]);
                    continue;
                }

                // 4:4:4 完整 MCU：一次装载宽化同时产 Y/Cb/Cr 三块（JE-N1，沙盒 0.645-0.721 于
                // Y 独立 + 色度 dual；同一 8×8 RGBA 区域原先被装载两次、R/G/B 宽化两遍）。
                // 三块 FDCT 后仍按 Y→Cb→Cr 顺序写熵码，产物与原路径逐字节一致。
                // 边界 MCU 与 4:2:0 走下方原路径。
                if (!gray && hMax == 1 && vMax == 1
                    && mcuX * 8 + 8 <= width && mcuRow * 8 + 8 <= height
                    && TryEncodeMcu444Triple(rgba, stride, mcuX * 8, mcuRow * 8, yBlock, cbBlock, crBlock, luminanceQuant, chrominanceQuant, scratch))
                {
                    EncodeBlockTimed(ref bitWriter, yBlock, luminanceDc, luminanceAc, ref dcPredictors[0]);
                    EncodeBlockTimed(ref bitWriter, cbBlock, chrominanceDc, chrominanceAc, ref dcPredictors[1]);
                    EncodeBlockTimed(ref bitWriter, crBlock, chrominanceDc, chrominanceAc, ref dcPredictors[2]);
                    continue;
                }

                // 亮度 4 块（4:2:0）或 1 块（4:4:4）
                for (var by = 0; by < vMax; by++)
                {
                    for (var bx = 0; bx < hMax; bx++)
                    {
                        EncodeLuminanceBlock(rgba, stride, width, height, mcuX * mcuWidth + bx * 8, mcuRow * mcuHeight + by * 8, yBlock, luminanceQuant, scratch);
                        EncodeBlockTimed(ref bitWriter, yBlock, luminanceDc, luminanceAc, ref dcPredictors[0]);
                    }
                }

                // 色度：仅 4:2:0（hMax=vMax=2）的完整 MCU 走一次装配（同一 16×16 区域同时产 Cb 与 Cr，RGB 宽化共用），
                // 4:4:4 的完整块走 dual 装配（W-N25：同一 8×8 区域一次装载与宽化产两块），
                // 灰度与边界 MCU 仍走原有的单分量路径。
                if ((hMax != 2 || vMax != 2 ||
                    !TryEncodeChromaPair(rgba, stride, width, height, mcuX * mcuWidth, mcuRow * mcuHeight, cbBlock, crBlock, chrominanceQuant, scratch))
                    && (hMax != 1 || vMax != 1 ||
                        !TryEncodeChromaPair444(rgba, stride, width, height, mcuX * mcuWidth, mcuRow * mcuHeight, cbBlock, crBlock, chrominanceQuant, scratch)))
                {
                    EncodeChromaBlock(rgba, stride, width, height, mcuX * mcuWidth, mcuRow * mcuHeight, hMax, vMax, chroma: 0, cbBlock, chrominanceQuant, scratch);
                    EncodeChromaBlock(rgba, stride, width, height, mcuX * mcuWidth, mcuRow * mcuHeight, hMax, vMax, chroma: 1, crBlock, chrominanceQuant, scratch);
                }

                EncodeBlockTimed(ref bitWriter, cbBlock, chrominanceDc, chrominanceAc, ref dcPredictors[1]);
                EncodeBlockTimed(ref bitWriter, crBlock, chrominanceDc, chrominanceAc, ref dcPredictors[2]);
            }
        }

        bitWriter.Flush();
        position = bitWriter.Position;
        WriteMarker(buffer, ref position, 0xD9);

        if (traceEncode)
        {
            var ticksToMs = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            EncodePhaseMs = (
                _sampleTicks * ticksToMs,
                _dctTicks * ticksToMs,
                _huffmanTicks * ticksToMs,
                (System.Diagnostics.Stopwatch.GetTimestamp() - encodeStart) * ticksToMs);
            _sampleTicks = 0;
            _dctTicks = 0;
            _huffmanTicks = 0;
        }

        if (!direct)
        {
            if (destination.Length < position)
            {
                bytesWritten = position;
                error = EncodeError.BufferTooSmall;
                BufferPool.Return(rented!);
                return false;
            }

            buffer[..position].CopyTo(destination);
            BufferPool.Return(rented!);
        }

        bytesWritten = position;
        return true;
    }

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

    private static void EncodeBlock(ref JpegBitWriter writer, int[] block, HuffmanEncodeTable dcTable, HuffmanEncodeTable acTable, ref int dcPredictor)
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
                var zrl = acTable.EntryOf(0xF0);
                System.Runtime.CompilerServices.Unsafe.Add(ref codesRef, count) = (int)(zrl >> 16);
                System.Runtime.CompilerServices.Unsafe.Add(ref lensRef, count) = (byte)(zrl & 0xFFFF);
                count++;
                run -= 16;
            }

            var size = EntropyCategory.Log2(value);
            var symbol = (run << 4) | size;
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
            var eob = acTable.EntryOf(0);
            System.Runtime.CompilerServices.Unsafe.Add(ref codesRef, count) = (int)(eob >> 16);
            System.Runtime.CompilerServices.Unsafe.Add(ref lensRef, count) = (byte)(eob & 0xFFFF);
            count++;
        }

        // 诊断细分：符号生成段（zigzag 扫描 + Log2 + 查表拼接）与位写段分开计时，
        // 用于熵段内部构成取证（PhaseTrace 式开关，生产零开销）。
        if (ProfileSymbols) SymbolTicks += System.Diagnostics.Stopwatch.GetTimestamp() - _symStart;

        writer.WriteBlock(codeBuffer, lenBuffer, count);
    }


    /// <summary>诊断：符号生成段起点（仅 <see cref="ProfileSymbols"/> 下有意义）。</summary>
    private static long _symStart;

    /// <summary>诊断：符号生成段累计 tick（仅 <see cref="ProfileSymbols"/> 下累加）。</summary>
    internal static long SymbolTicks;

    /// <summary>诊断（ProfileSymbols）：AC 扫描总次数（63/块）与其中非零系数数，量零系数占比。</summary>
    internal static long NonZeroScanCount;
    internal static long NonZeroCount;

    /// <summary>诊断（ProfileSymbols）：AC 符号的 run 直方图（桶 0-15 = run 0-15，桶 16 = ≥16 ZRL）。</summary>
    internal static readonly long[] RunHistogram = new long[17];

    /// <summary>诊断：符号生成段计时开关（仅取证时开）。</summary>
    internal static bool ProfileSymbols;

    private static int EncodeAmplitude(int value, int category) =>
        value >= 0 ? value : value + (1 << category) - 1;

    /// <summary>自然顺序 → zigzag 顺序（DQT 载荷与量化索引都用 zigzag 序）。</summary>
    private static byte[] ToZigZagOrder(byte[] natural)
    {
        var result = new byte[64];
        for (var zigzag = 0; zigzag < 64; zigzag++) result[zigzag] = natural[ZigZag.ToNatural[zigzag]];
        return result;
    }

    private static byte[] ScaleQuantTable(byte[] table, int quality)
    {
        var scale = quality < 50 ? 5000 / quality : 200 - quality * 2;
        var result = new byte[64];
        for (var i = 0; i < 64; i++)
        {
            var value = (table[i] * scale + 50) / 100;
            result[i] = (byte)Math.Clamp(value, 1, 255);
        }

        return result;
    }

    private static void WriteHuffmanTable(Span<byte> buffer, ref int position, byte tableClass, byte[] counts, byte[] values)
    {
        buffer[position++] = tableClass;
        foreach (var count in counts) buffer[position++] = count;
        foreach (var value in values) buffer[position++] = value;
    }

    private static void WriteMarker(Span<byte> buffer, ref int position, byte marker)
    {
        buffer[position++] = 0xFF;
        buffer[position++] = marker;
    }

    private static void WriteUInt16BigEndian(Span<byte> buffer, ref int position, ushort value)
    {
        buffer[position++] = (byte)(value >> 8);
        buffer[position++] = (byte)value;
    }

    // T.81 Annex K.3 标准 Huffman 表
    private static readonly byte[] StandardDcLuminanceCounts = [0, 1, 5, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0];
    private static readonly byte[] StandardDcLuminanceValues = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11];
    private static readonly byte[] StandardAcLuminanceCounts = [0, 2, 1, 3, 3, 2, 4, 3, 5, 5, 4, 4, 0, 0, 1, 0x7D];
    private static readonly byte[] StandardAcLuminanceValues =
    [
        0x01, 0x02, 0x03, 0x00, 0x04, 0x11, 0x05, 0x12, 0x21, 0x31, 0x41, 0x06, 0x13, 0x51, 0x61, 0x07,
        0x22, 0x71, 0x14, 0x32, 0x81, 0x91, 0xA1, 0x08, 0x23, 0x42, 0xB1, 0xC1, 0x15, 0x52, 0xD1, 0xF0,
        0x24, 0x33, 0x62, 0x72, 0x82, 0x09, 0x0A, 0x16, 0x17, 0x18, 0x19, 0x1A, 0x25, 0x26, 0x27, 0x28,
        0x29, 0x2A, 0x34, 0x35, 0x36, 0x37, 0x38, 0x39, 0x3A, 0x43, 0x44, 0x45, 0x46, 0x47, 0x48, 0x49,
        0x4A, 0x53, 0x54, 0x55, 0x56, 0x57, 0x58, 0x59, 0x5A, 0x63, 0x64, 0x65, 0x66, 0x67, 0x68, 0x69,
        0x6A, 0x73, 0x74, 0x75, 0x76, 0x77, 0x78, 0x79, 0x7A, 0x83, 0x84, 0x85, 0x86, 0x87, 0x88, 0x89,
        0x8A, 0x92, 0x93, 0x94, 0x95, 0x96, 0x97, 0x98, 0x99, 0x9A, 0xA2, 0xA3, 0xA4, 0xA5, 0xA6, 0xA7,
        0xA8, 0xA9, 0xAA, 0xB2, 0xB3, 0xB4, 0xB5, 0xB6, 0xB7, 0xB8, 0xB9, 0xBA, 0xC2, 0xC3, 0xC4, 0xC5,
        0xC6, 0xC7, 0xC8, 0xC9, 0xCA, 0xD2, 0xD3, 0xD4, 0xD5, 0xD6, 0xD7, 0xD8, 0xD9, 0xDA, 0xE1, 0xE2,
        0xE3, 0xE4, 0xE5, 0xE6, 0xE7, 0xE8, 0xE9, 0xEA, 0xF1, 0xF2, 0xF3, 0xF4, 0xF5, 0xF6, 0xF7, 0xF8,
        0xF9, 0xFA,
    ];

    private static readonly byte[] StandardDcChrominanceCounts = [0, 3, 1, 1, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0];
    private static readonly byte[] StandardDcChrominanceValues = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11];
    private static readonly byte[] StandardAcChrominanceCounts = [0, 2, 1, 2, 4, 4, 3, 4, 7, 5, 4, 4, 0, 1, 2, 0x77];
    private static readonly byte[] StandardAcChrominanceValues =
    [
        0x00, 0x01, 0x02, 0x03, 0x11, 0x04, 0x05, 0x21, 0x31, 0x06, 0x12, 0x41, 0x51, 0x07, 0x61, 0x71,
        0x13, 0x22, 0x32, 0x81, 0x08, 0x14, 0x42, 0x91, 0xA1, 0xB1, 0xC1, 0x09, 0x23, 0x33, 0x52, 0xF0,
        0x15, 0x62, 0x72, 0xD1, 0x0A, 0x16, 0x24, 0x34, 0xE1, 0x25, 0xF1, 0x17, 0x18, 0x19, 0x1A, 0x26,
        0x27, 0x28, 0x29, 0x2A, 0x35, 0x36, 0x37, 0x38, 0x39, 0x3A, 0x43, 0x44, 0x45, 0x46, 0x47, 0x48,
        0x49, 0x4A, 0x53, 0x54, 0x55, 0x56, 0x57, 0x58, 0x59, 0x5A, 0x63, 0x64, 0x65, 0x66, 0x67, 0x68,
        0x69, 0x6A, 0x73, 0x74, 0x75, 0x76, 0x77, 0x78, 0x79, 0x7A, 0x82, 0x83, 0x84, 0x85, 0x86, 0x87,
        0x88, 0x89, 0x8A, 0x92, 0x93, 0x94, 0x95, 0x96, 0x97, 0x98, 0x99, 0x9A, 0xA2, 0xA3, 0xA4, 0xA5,
        0xA6, 0xA7, 0xA8, 0xA9, 0xAA, 0xB2, 0xB3, 0xB4, 0xB5, 0xB6, 0xB7, 0xB8, 0xB9, 0xBA, 0xC2, 0xC3,
        0xC4, 0xC5, 0xC6, 0xC7, 0xC8, 0xC9, 0xCA, 0xD2, 0xD3, 0xD4, 0xD5, 0xD6, 0xD7, 0xD8, 0xD9, 0xDA,
        0xE2, 0xE3, 0xE4, 0xE5, 0xE6, 0xE7, 0xE8, 0xE9, 0xEA, 0xF2, 0xF3, 0xF4, 0xF5, 0xF6, 0xF7, 0xF8,
        0xF9, 0xFA,
    ];
}

/// <summary>熵编码位写入：MSB 优先，0xFF 后插入 0x00。</summary>
internal ref struct JpegBitWriter
{
    private readonly Span<byte> _buffer;
    private int _position;
    private ulong _accumulator;
    private int _bitCount;

    public JpegBitWriter(Span<byte> buffer, int position)
    {
        _buffer = buffer;
        _position = position;
        _accumulator = 0;
        _bitCount = 0;
    }

    public readonly int Position => _position;

    /// <summary>
    /// 写入 <paramref name="count"/> 位。64 位累加器一次拼接，再按字节落盘（0xFF 后补 0x00）。
    /// 沙盒：200 万组真实量级 AC 符号 31.34 → 12.84 ms（2.44×，`--kernel jpeg-writebits`）。
    /// </summary>
    /// <summary>诊断：位写入段累计 tick（仅 PhaseTrace 下累加）。</summary>
    internal static long WriteTicks;

    internal static bool ProfileWrites;

    public void WriteBits(int value, int count)
    {
        if (count == 0) return;

        long writeStart = ProfileWrites ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;

        _accumulator = (_accumulator << count) | ((uint)value & ((1u << count) - 1));
        _bitCount += count;
        while (_bitCount >= 8)
        {
            _bitCount -= 8;
            var b = (byte)(_accumulator >> _bitCount);
            _buffer[_position++] = b;
            if (b == 0xFF) _buffer[_position++] = 0x00;
        }

        if (ProfileWrites) WriteTicks += System.Diagnostics.Stopwatch.GetTimestamp() - writeStart;
    }

    /// <summary>
    /// 批量写入一个块的码字：codes[i] 已把码字与振幅拼好，lens[i] 是总位数。
    /// 相比逐符号 WriteBits，省掉每符号的函数调用与重复的 count==0 检查；
    /// 落盘在 bits≥32 时一次写 4 字节（SWAR 查 0xFF），无 0xFF 时命中率约 98.4%。
    /// 汇编级简化（2026-11-29，JitDisasm 驱动）：①_accumulator/_bitCount/_position 提为局部
    /// 驻留寄存器（ref struct 字段原先每符号 3-4 次栈帧往返）；②codes/lens/_buffer 索引走
    /// Unsafe.Add（调用方保证 i&lt;count≤64 与 pos+4≤_buffer.Length，消每符号与每落盘字节的
    /// bounds check）；③4 字节整写用 ReverseEndianness + Unsafe.WriteUnaligned（一次 store
    /// 替代四次字节 store）。语义与产物与原实现逐字节一致。
    /// </summary>
    public void WriteBlock(scoped ReadOnlySpan<int> codes, scoped ReadOnlySpan<byte> lens, int count)
    {
        var wStart = ProfileWrites ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
        ref var codesRef = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(codes);
        ref var lensRef = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(lens);
        ref var bufRef = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(_buffer);
        var acc = _accumulator;
        var bits = _bitCount;
        var pos = _position;

        for (var i = 0; i < count; i++)
        {
            var length = System.Runtime.CompilerServices.Unsafe.Add(ref lensRef, i);
            // (uint) 中转是必要的：CS0675 拦截 int→ulong 的符号扩展，先转无符号再转 64 位
            var code = System.Runtime.CompilerServices.Unsafe.Add(ref codesRef, i);
            acc = (acc << length) | (ulong)(uint)(code & ((1 << length) - 1));
            bits += length;
            while (bits >= 32)
            {
                bits -= 32;
                var word = (uint)(acc >> bits);
                // 零字节检测：word 的 0xFF 字节取反后为 0x00；假阳性只影响速度不影响正确性
                var inverted = ~word;
                if (((inverted - 0x01010101u) & ~inverted & 0x80808080u) == 0)
                {
                    System.Runtime.CompilerServices.Unsafe.WriteUnaligned(
                        ref System.Runtime.CompilerServices.Unsafe.Add(ref bufRef, pos),
                        System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(word));
                    pos += 4;
                }
                else
                {
                    for (var shift = 24; shift >= 0; shift -= 8)
                    {
                        var b = (byte)(word >> shift);
                        System.Runtime.CompilerServices.Unsafe.Add(ref bufRef, pos++) = b;
                        if (b == 0xFF) System.Runtime.CompilerServices.Unsafe.Add(ref bufRef, pos++) = 0x00;
                    }
                }
            }
        }

        _accumulator = acc;
        _bitCount = bits;
        _position = pos;

        if (ProfileWrites) WriteTicks += System.Diagnostics.Stopwatch.GetTimestamp() - wStart;
    }

    public void Flush()
    {
        while (_bitCount > 0) WriteBits(1, 1); // 用 1 填充到字节边界
    }
}

/// <summary>编码用 Huffman 表：规范码（MSB 优先写出）。</summary>
/// <remarks>
/// 汇编级简化（2026-11-30 ENC-N1，JitDisasm 驱动）：原形态 _codes(ushort[]) 与 _lengths(byte[])
/// 双数组，每符号两次 load（word + byte）且每次解引用数组各带一次 null check
/// （汇编 `cmp byte ptr [r9], r9b` ×2）。合并为单表 uint[]：一项 = (code &lt;&lt; 16) | length，
/// 每符号一次 32 位 load、一次 null check；length 兜底（未定义符号 length=1）移到建表期
/// 一次 256 项填充，热路径无 cmove。产物与原实现逐字节一致。
/// </remarks>
internal sealed class HuffmanEncodeTable
{
    private readonly uint[] _entries = new uint[256];

    private HuffmanEncodeTable()
    {
    }

    public static HuffmanEncodeTable Build(byte[] counts, byte[] values)
    {
        var table = new HuffmanEncodeTable();
        var code = 0;
        var index = 0;
        for (var length = 1; length <= 16; length++)
        {
            for (var i = 0; i < counts[length - 1]; i++)
            {
                if (index >= values.Length) break;
                var symbol = values[index++];
                table._entries[symbol] = ((uint)code << 16) | (uint)length;
                code++;
            }

            code <<= 1;
        }

        // 未定义符号：code=0、length 兜底 1（与原 LengthOf 的 cmove 同语义，移到建表期）
        for (var symbol = 0; symbol < 256; symbol++)
        {
            if ((table._entries[symbol] & 0xFFFF) == 0) table._entries[symbol] = 1;
        }

        return table;
    }

    /// <summary>符号对应的打包项（高 16 位码字、低 16 位码长）。</summary>
    /// <remarks>汇编级简化（2026-11-29 K9）：EncodeBlock 汇编显示每符号 CodeOf/LengthOf 各残留
    /// 一次 cmp+jae bounds check。符号值域由调用方保证（DC category ≤ 15、AC 符号 = run&lt;&lt;4|size ≤ 0xFF、
    /// ZRL/EOB 为 0xF0/0x00），表长 256 恒定，改 Unsafe.Add 消去检查（GetArrayDataReference 是 JIT intrinsic）。
    /// 2026-11-30 ENC-N1：双表合并后每次取用只剩一次 load 与一次数组引用 null check。</remarks>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    public uint EntryOf(int symbol) =>
        System.Runtime.CompilerServices.Unsafe.Add(
            ref System.Runtime.InteropServices.MemoryMarshal.GetArrayDataReference(_entries), symbol);
}
