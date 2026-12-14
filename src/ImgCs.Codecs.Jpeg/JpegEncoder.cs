// JPEG 编码（基线、标准 Huffman 表、4:2:0/4:4:4/灰度）：T.81 Annex K 表 + 整数 FDCT + 两段式输出。
using System.Buffers;
using ImgCs.Codecs.Jpeg.Kernels;
using ImgCs.Core;
using ImgCs.Primitives.Memory;

namespace ImgCs.Codecs.Jpeg;

internal static partial class JpegEncoder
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

    internal static bool EncodeCore(in EncodeRequest<JpegEncodeOptions> request, out int bytesWritten, out EncodeError error, out EncodeWarning warnings)
    {
        bytesWritten = 0;
        error = EncodeError.None;
        warnings = EncodeWarning.None;
        var rgba = request.Source.Pixels;
        var width = request.Source.Width;
        var height = request.Source.Height;
        var stride = request.Source.Stride;
        var options = request.Options;
        var destination = request.Destination;

        // Quality 已由 JpegEncodeOptions 的 init 校验（结构性非法在构造时抛，ADR-022）。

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

        var metadata = MetadataWriter.ApplyPolicy(options.Metadata, options.MetadataPolicy, out warnings);
        var bound = GetMaxEncodedSize(width, height) + (int)JpegMetadataWriter.GetOverhead(metadata);
        // 调用方缓冲达到上界（常态）时直接写目标缓冲：零临时缓冲、零整产物拷贝、零池常驻。
        // 不足上界时（两段式容量查询）用池缓冲编码，最终按实际 position 判容量并返回 BufferTooSmall。
        var direct = destination.Length >= bound;
        using var rented = direct ? default : new PooledBuffer(bound);
        Span<byte> buffer = direct ? destination : rented.View;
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

        // 元数据段（ADR-035，IR-02）：SOI/APP0 之后、DQT 之前。
        if (!metadata.IsEmpty)
        {
            JpegMetadataWriter.Write(buffer, ref position, metadata, out var writeWarnings);
            warnings |= writeWarnings;
        }

        var luminanceQuant = ToZigZagOrder(ScaleQuantTable(LuminanceQuantZigZag, options.Quality));
        var chrominanceQuant = ToZigZagOrder(ScaleQuantTable(ChrominanceQuantZigZag, options.Quality));

        // IR-13：按内容优化 Huffman 表（默认关闭）。P1-1（2026-12-14）：统计遍同时缓存
        // 量化后系数，发射遍直接回放，省掉第二遍采样 + FDCT + 量化（产物逐字节不变）。
        byte[]? yCache = null;
        byte[]? cbCache = null;
        byte[]? crCache = null;
        var tables = options.OptimizeHuffmanTables
            ? CountAndOptimize(rgba, stride, width, height, gray, hMax, vMax, luminanceQuant, chrominanceQuant, out yCache, out cbCache, out crCache)
            : HuffmanTableSet.Standard;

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

        // DHT（标准表或按内容优化的表）
        WriteMarker(buffer, ref position, 0xC4);
        var dhtLength = 2 + 17 + tables.DcLuminanceValues.Length + 17 + tables.AcLuminanceValues.Length;
        if (!gray) dhtLength += 17 + tables.DcChrominanceValues.Length + 17 + tables.AcChrominanceValues.Length;
        WriteUInt16BigEndian(buffer, ref position, (ushort)dhtLength);
        WriteHuffmanTable(buffer, ref position, 0x00, tables.DcLuminanceCounts, tables.DcLuminanceValues);
        WriteHuffmanTable(buffer, ref position, 0x10, tables.AcLuminanceCounts, tables.AcLuminanceValues);
        if (!gray)
        {
            WriteHuffmanTable(buffer, ref position, 0x01, tables.DcChrominanceCounts, tables.DcChrominanceValues);
            WriteHuffmanTable(buffer, ref position, 0x11, tables.AcChrominanceCounts, tables.AcChrominanceValues);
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
        var luminanceDc = HuffmanEncodeTable.Build(tables.DcLuminanceCounts, tables.DcLuminanceValues);
        var luminanceAc = HuffmanEncodeTable.Build(tables.AcLuminanceCounts, tables.AcLuminanceValues);
        var chrominanceDc = gray ? luminanceDc : HuffmanEncodeTable.Build(tables.DcChrominanceCounts, tables.DcChrominanceValues);
        var chrominanceAc = gray ? luminanceAc : HuffmanEncodeTable.Build(tables.AcChrominanceCounts, tables.AcChrominanceValues);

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

        void ReturnCaches()
        {
            if (yCache is not null) { BufferPool.Return(yCache); yCache = null; }
            if (cbCache is not null) { BufferPool.Return(cbCache); cbCache = null; }
            if (crCache is not null) { BufferPool.Return(crCache); crCache = null; }
        }

        if (yCache is not null)
        {
            // P1-1 回放路径：系数来自统计遍缓存，块的产出顺序与下方采样路径一致
            // （每 MCU：Y 共 hMax×vMax 块，然后 Cb、Cr），产物逐字节不变。
            var yIndex = 0;
            var cIndex = 0;
            var yPerMcu = gray ? 1 : hMax * vMax;
            for (var mcuRow = 0; mcuRow < mcuRows; mcuRow++)
            {
                for (var mcuX = 0; mcuX < mcuColumns; mcuX++)
                {
                    if (gray)
                    {
                        LoadBlock(yCache, yIndex++, yBlock);
                        EncodeBlockTimed(ref bitWriter, yBlock, luminanceDc, luminanceAc, ref dcPredictors[0]);
                        continue;
                    }

                    for (var b = 0; b < yPerMcu; b++)
                    {
                        LoadBlock(yCache, yIndex++, yBlock);
                        EncodeBlockTimed(ref bitWriter, yBlock, luminanceDc, luminanceAc, ref dcPredictors[0]);
                    }

                    LoadBlock(cbCache!, cIndex, cbBlock);
                    LoadBlock(crCache!, cIndex++, crBlock);
                    EncodeBlockTimed(ref bitWriter, cbBlock, chrominanceDc, chrominanceAc, ref dcPredictors[1]);
                    EncodeBlockTimed(ref bitWriter, crBlock, chrominanceDc, chrominanceAc, ref dcPredictors[2]);
                }
            }

            ReturnCaches();
        }
        else
        {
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
            if (!EncodeDestinationGuard.Ensure(destination, position, out bytesWritten, out error)) return false;

            buffer[..position].CopyTo(destination);
        }

        bytesWritten = position;
        return true;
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

