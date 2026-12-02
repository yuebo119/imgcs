// GIF 编解码（GIF89a）：LZW、调色板、透明索引；只解首帧（帧处置忽略）。编码用中位切分量化（ADR-GIF-QUANT）。
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using ImgCs.Core;
using ImgCs.Primitives.Memory;

namespace ImgCs.Codecs.Gif;

internal static class GifCodec
{
    /// <summary>分段归因开关：只在诊断入口打开，生产路径保持 false（零计时开销）。</summary>
    internal static bool PhaseTrace;

    /// <summary>诊断：量化走的是直方图路径还是精确路径，以及精确路径的唯一色数。</summary>
    internal static (bool UseHistogram, int UniqueColors) QuantizeDiag;

    /// <summary>诊断：量化内部三段（颜色统计 / MedianCut / 像素映射）的耗时。</summary>
    internal static (double HistogramMs, double MedianCutMs, double MapMs) QuantizeBreakdown;

    /// <summary>编码分段归因（诊断用）：透明扫描 / 量化（统计+MedianCut+映射）/ LZW。</summary>
    internal static (double AlphaScanMs, double QuantizeMs, double LzwMs, double TotalMs) EncodePhaseMs;

    /// <summary>内存归因（诊断用）：非 null 时按段记录线程分配字节增量。</summary>
    internal static List<(string Label, long Bytes)>? AllocTrace;

    internal static long AllocNow() => AllocTrace is null ? 0 : GC.GetAllocatedBytesForCurrentThread();

    internal static void AllocMark(string label, ref long start)
    {
        if (AllocTrace is null) return;
        var now = GC.GetAllocatedBytesForCurrentThread();
        AllocTrace.Add((label, now - start));
        start = now;
    }

    private static long _alphaTicks;
    private static long _quantizeTicks;
    private static long _lzwTicks;

    public static bool TryDecode(in DecodeRequest request, out DecodeResult result)
    {
        if (!TryParseHeader(request.Input, out var header, out var error))
        {
            result = DecodeResult.Failure(error);
            return false;
        }

        var info = new ImageInfo(ImageFormat.Gif, header.Width, header.Height, 8, header.HasTransparency, header.IsInterlaced);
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

        var decoded = Decode(request.Input, header, destination.Pixels, destination.Stride, out error);
        result = decoded ? new DecodeResult(info, DecodeError.None, allocatedRgba) : DecodeResult.Failure(error);
        return decoded;
    }

    public static int GetMaxEncodedSize(int width, int height) => 13 + 768 + width * height * 2 + width * height / 255 + 64;

    public static bool TryEncode(in EncodeRequest<GifEncodeOptions> request, out EncodeResult result)
    {
        if (!request.TryPrepare(out var error))
        {
            result = EncodeResult.Failure(error);
            return false;
        }

        var encoded = EncodeCore(in request, out var bytesWritten, out error);
        result = new EncodeResult(bytesWritten, error);
        return encoded;
    }

    private static bool EncodeCore(in EncodeRequest<GifEncodeOptions> request, out int bytesWritten, out EncodeError error)
    {
        bytesWritten = 0;
        error = EncodeError.None;
        var rgba = request.Source.Pixels;
        var width = request.Source.Width;
        var height = request.Source.Height;
        var sourceStride = request.Source.Stride;
        var options = request.Options;
        var destination = request.Destination;

        var trace = PhaseTrace;
        var encodeStart = trace ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;

        var hasTransparency = false;
        for (var y = 0; y < height && !hasTransparency; y++)
        {
            var row = y * sourceStride;
            for (var x = 0; x < width; x++)
            {
                if (rgba[row + x * 4 + 3] < 128)
                {
                    hasTransparency = options.Transparency;
                    break;
                }
            }
        }

        var afterAlphaScan = trace ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;

        var paletteSize = hasTransparency ? 255 : 256;
        var allocStart = AllocNow();
        // indices 与输出缓冲都走池租借（ADR-003）。池返回的数组可能大于请求，indices 的有效长度是像素数
        var pixelCount = width * height;
        var indices = BufferPool.Rent(pixelCount, out var indicesView);
        var bound = GetMaxEncodedSize(width, height);
        var rented = BufferPool.Rent(bound);
        try
        {
            AllocMark("indices", ref allocStart);
            var palette = Quantizer.Build(rgba, width, height, sourceStride, paletteSize, hasTransparency, indicesView, out var usedColors);
            AllocMark("quantize", ref allocStart);

            var afterQuantize = trace ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;

            var logicalPaletteSize = 2;
            while (logicalPaletteSize < Math.Max(2, usedColors + (hasTransparency ? 1 : 0))) logicalPaletteSize <<= 1;
            logicalPaletteSize = Math.Min(256, logicalPaletteSize);

            var position = 0;
            WriteAscii(rented, ref position, "GIF89a");
            rented[position++] = (byte)width;
            rented[position++] = (byte)(width >> 8);
            rented[position++] = (byte)height;
            rented[position++] = (byte)(height >> 8);
            rented[position++] = (byte)(0x80 | (BitsForSize(logicalPaletteSize) - 1)); // 全局颜色表
            rented[position++] = 0;
            rented[position++] = 0;

            for (var i = 0; i < logicalPaletteSize; i++)
            {
                var (r, g, b) = i < usedColors ? palette[i] : ((byte)0, (byte)0, (byte)0);
                rented[position++] = r;
                rented[position++] = g;
                rented[position++] = b;
            }

            if (hasTransparency)
            {
                rented[position++] = 0x21;
                rented[position++] = 0xF9;
                rented[position++] = 4;
                rented[position++] = 0x01; // 透明索引有效
                rented[position++] = 0;
                rented[position++] = 0;
                rented[position++] = (byte)usedColors; // 透明索引放在调色板末尾之后
                rented[position++] = 0;
            }

            rented[position++] = 0x2C;
            rented[position++] = 0;
            rented[position++] = 0;
            rented[position++] = 0;
            rented[position++] = 0;
            rented[position++] = (byte)width;
            rented[position++] = (byte)(width >> 8);
            rented[position++] = (byte)height;
            rented[position++] = (byte)(height >> 8);
            rented[position++] = 0; // 无局部颜色表、无交错

            var lzw = LzwEncoder.Encode(indicesView, 8, out var lzwLength);
            AllocMark("lzw", ref allocStart);
            var afterLzw = trace ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            try
            {
                rented[position++] = 8; // 最小码长
                position += WriteSubBlocks(rented.AsSpan(position), lzw.AsSpan(0, lzwLength));
            }
            finally
            {
                BufferPool.Return(lzw);
            }
            rented[position++] = 0x3B;

            if (destination.Length < position)
            {
                bytesWritten = position;
                error = EncodeError.BufferTooSmall;
                return false;
            }

            rented.AsSpan(0, position).CopyTo(destination);
            bytesWritten = position;

            if (trace)
            {
                var ticksToMs = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                _alphaTicks = afterAlphaScan - encodeStart;
                _quantizeTicks = afterQuantize - afterAlphaScan;
                _lzwTicks = afterLzw - afterQuantize;
                EncodePhaseMs = (
                    _alphaTicks * ticksToMs,
                    _quantizeTicks * ticksToMs,
                    _lzwTicks * ticksToMs,
                    (System.Diagnostics.Stopwatch.GetTimestamp() - encodeStart) * ticksToMs);
            }

            return true;
        }
        finally
        {
            BufferPool.Return(rented);
            BufferPool.Return(indices);
        }
    }

    private static int BitsForSize(int size)
    {
        var bits = 1;
        while ((1 << bits) < size) bits++;
        return bits;
    }

    private static void WriteAscii(byte[] destination, ref int position, string text)
    {
        for (var i = 0; i < text.Length; i++) destination[position++] = (byte)text[i];
    }

    private static int WriteSubBlocks(Span<byte> destination, ReadOnlySpan<byte> data)
    {
        var position = 0;
        var offset = 0;
        while (offset < data.Length)
        {
            var count = Math.Min(255, data.Length - offset);
            destination[position++] = (byte)count;
            data.Slice(offset, count).CopyTo(destination.Slice(position));
            position += count;
            offset += count;
        }

        destination[position++] = 0;
        return position;
    }

    private readonly struct Header
    {
        public readonly int Width;
        public readonly int Height;
        public readonly int PaletteOffset;
        public readonly int PaletteLength;
        public readonly bool HasTransparency;
        public readonly bool IsInterlaced;

        public Header(int width, int height, int paletteOffset, int paletteLength, bool hasTransparency, bool isInterlaced)
        {
            Width = width;
            Height = height;
            PaletteOffset = paletteOffset;
            PaletteLength = paletteLength;
            HasTransparency = hasTransparency;
            IsInterlaced = isInterlaced;
        }
    }

    private static bool TryParseHeader(ReadOnlySpan<byte> data, out Header header, out DecodeError error)
    {
        header = default;
        error = DecodeError.None;

        if (data.Length < 13)
        {
            error = DecodeError.Truncated;
            return false;
        }

        if (!(data[..6].SequenceEqual("GIF87a"u8) || data[..6].SequenceEqual("GIF89a"u8)))
        {
            error = DecodeError.InvalidSignature;
            return false;
        }

        var width = data[6] | data[7] << 8;
        var height = data[8] | data[9] << 8;
        if (width <= 0 || height <= 0) { error = DecodeError.InvalidData; return false; }
        if (!DecodeOptions.Default.IsValid(width, height)) { error = DecodeError.DimensionTooLarge; return false; }

        var packed = data[10];
        var paletteOffset = 13;
        var paletteLength = 0;
        var hasTransparency = false;
        var isInterlaced = false;

        var position = 13;
        if ((packed & 0x80) != 0)
        {
            var entries = 1 << ((packed & 0x07) + 1);
            var bytes = entries * 3;
            if (position + bytes > data.Length) { error = DecodeError.Truncated; return false; }
            paletteLength = bytes;
            position += bytes;
        }

        // 扫描扩展块以确定首帧是否带透明索引（TryReadInfo 需要报告）。
        var scan = position;
        while (scan + 1 < data.Length)
        {
            var block = data[scan];
            if (block == 0x3B) break;
            if (block == 0x2C)
            {
                if (scan + 10 <= data.Length) isInterlaced = (data[scan + 9] & 0x40) != 0;
                break;
            }

            if (block != 0x21) break;
            var label = data[scan + 1];
            scan += 2;
            if (label == 0xF9 && scan + 4 < data.Length && data[scan] == 4)
            {
                hasTransparency = (data[scan + 1] & 0x01) != 0;
                break;
            }

            // 跳过子块
            while (scan < data.Length)
            {
                var size = data[scan++];
                if (size == 0) break;
                scan += size;
            }
        }

        header = new Header(width, height, paletteOffset, paletteLength, hasTransparency, isInterlaced);
        return true;
    }

    /// <summary>
    /// 只读画布尺寸与全局调色板位置，供动画帧枚举（ADR-019）使用。
    /// 不做首帧扫描——帧枚举自己会遍历全部块。
    /// </summary>
    internal static bool TryParseHeaderForFrames(
        ReadOnlySpan<byte> data,
        out int width,
        out int height,
        out int paletteOffset,
        out int paletteLength,
        out DecodeError error)
    {
        width = 0;
        height = 0;
        paletteOffset = 0;
        paletteLength = 0;
        error = DecodeError.None;

        if (data.Length < 13)
        {
            error = DecodeError.Truncated;
            return false;
        }

        if (!(data[..6].SequenceEqual("GIF87a"u8) || data[..6].SequenceEqual("GIF89a"u8)))
        {
            error = DecodeError.InvalidSignature;
            return false;
        }

        width = data[6] | (data[7] << 8);
        height = data[8] | (data[9] << 8);
        if (width <= 0 || height <= 0)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        if (!DecodeOptions.Default.IsValid(width, height))
        {
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        var packed = data[10];
        paletteOffset = 13;
        if ((packed & 0x80) != 0)
        {
            var entries = 1 << ((packed & 0x07) + 1);
            var bytes = entries * 3;
            if (paletteOffset + bytes > data.Length)
            {
                error = DecodeError.Truncated;
                return false;
            }

            paletteLength = bytes;
        }

        return true;
    }

    private static bool Decode(ReadOnlySpan<byte> data, Header header, Span<byte> destination, int stride, out DecodeError error)
    {
        error = DecodeError.None;
        var position = 13 + header.PaletteLength;
        var hasTransparency = header.HasTransparency;

        // 背景按规范忽略；画布默认透明（alpha=0）以免首帧未覆盖区域出现黑边。
        // 2026-11-27 实测：全画布无透明时跳过这 8.3 MB 的 Clear 只快 1.2%（PhotoLike 1.012×、
        // WhiteNoise 0.997×），未达 1.3× 准入线，不设条件分支（--kernel gif-clear-ab）。
        for (var y = 0; y < header.Height; y++)
        {
            destination.Slice(y * stride, header.Width * 4).Clear();
        }

        var transparentIndex = -1;
        var palette = data.Slice(header.PaletteOffset, header.PaletteLength);

        while (position < data.Length)
        {
            var block = data[position++];
            if (block == 0x3B) return true; // 结束

            if (block == 0x21) // 扩展
            {
                if (position >= data.Length) { error = DecodeError.Truncated; return false; }
                var label = data[position++];
                if (label == 0xF9)
                {
                    if (position + 6 > data.Length) { error = DecodeError.Truncated; return false; }
                    var size = data[position];
                    if (size != 4) { error = DecodeError.InvalidData; return false; }
                    var flags = data[position + 1];
                    transparentIndex = (flags & 0x01) != 0 ? data[position + 4] : -1;
                    hasTransparency = transparentIndex >= 0;
                    position += 5;
                    position++; // 终止符
                    continue;
                }

                if (!SkipSubBlocks(data, ref position, out error)) return false;
                continue;
            }

            if (block != 0x2C) { error = DecodeError.InvalidData; return false; }

            if (position + 9 > data.Length) { error = DecodeError.Truncated; return false; }
            var left = data[position] | data[position + 1] << 8;
            var top = data[position + 2] | data[position + 3] << 8;
            var width = data[position + 4] | data[position + 5] << 8;
            var height = data[position + 6] | data[position + 7] << 8;
            var imageFlags = data[position + 8];
            position += 9;

            var localPalette = palette;
            if ((imageFlags & 0x80) != 0)
            {
                var entries = 1 << ((imageFlags & 0x07) + 1);
                var bytes = entries * 3;
                if (position + bytes > data.Length) { error = DecodeError.Truncated; return false; }
                localPalette = data.Slice(position, bytes).ToArray();
                position += bytes;
            }

            var paletteTable = BuildPaletteTable(localPalette);

            if (width <= 0 || height <= 0) { error = DecodeError.InvalidData; return false; }
            if (position >= data.Length) { error = DecodeError.Truncated; return false; }

            var minCodeSize = data[position++];
            if (minCodeSize is < 2 or > 8) { error = DecodeError.InvalidData; return false; }

            var lzwData = CollectSubBlocks(data, ref position, out var lzwLength, out error);
            if (lzwData is null) return false;

            // 索引平面池化：GIF 的 LZW 需要整帧索引才能按交错行序散射，
            // 但缓冲本身可复用（ADR-003 检查方式第 1 条：分配不得随尺寸增长）。
            // 池化块的 Length 大于 width×height，而 LZW 以「写满输出」作为完整性判据，
            // 因此必须显式传实际像素数，不能依赖 output.Length。
            var indices = BufferPool.Rent(width * height);
            try
            {
                if (!LzwDecoder.TryDecode(lzwData.AsSpan(0, lzwLength), minCodeSize, indices, width * height, out error)) return false;

                var interlaced = (imageFlags & 0x40) != 0;
                var rowOrder = interlaced ? InterlacedRows(height) : null;
                var sourceIndex = 0;
                long expandStart = LzwDecoder.ProfileLzw ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                for (var row = 0; row < height; row++)
                {
                    var y = top + (rowOrder is null ? row : rowOrder[row]);
                    if (y < 0 || y >= header.Height) { sourceIndex += width; continue; }
                    var destinationRow = destination.Slice(y * stride, header.Width * 4);
                    var x = 0;

                    // 常见形态（无透明、无偏移、尺寸与画布一致）走调色板查表展开；其余走逐像素
                    if (left == 0 && width == header.Width && transparentIndex < 0)
                    {
                        ref byte dstRef = ref MemoryMarshal.GetReference(destinationRow);
                        var tablePixels = MemoryMarshal.Cast<byte, uint>(paletteTable.AsSpan());
                        for (; x < width; x++)
                        {
                            Unsafe.WriteUnaligned(ref Unsafe.Add(ref dstRef, x * 4), tablePixels[indices[sourceIndex++]]);
                        }

                        continue;
                    }

                    for (; x < width; x++)
                    {
                        var targetX = left + x;
                        var index = indices[sourceIndex++];
                        if (targetX < 0 || targetX >= header.Width) continue;
                        if (index == transparentIndex) continue; // 透明像素保留画布底色

                        var colorOffset = index * 3;
                        if (colorOffset + 2 >= localPalette.Length) continue;
                        var offset = targetX * 4;
                        destinationRow[offset] = localPalette[colorOffset];
                        destinationRow[offset + 1] = localPalette[colorOffset + 1];
                        destinationRow[offset + 2] = localPalette[colorOffset + 2];
                        destinationRow[offset + 3] = 255;
                    }
                }
                if (LzwDecoder.ProfileLzw) LzwDecoder.LastExpandMs = (System.Diagnostics.Stopwatch.GetTimestamp() - expandStart) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            }
            finally
            {
                BufferPool.Return(indices);
                BufferPool.Return(lzwData);
            }

            return true; // 只解首帧
        }

        return true;
    }

    /// <summary>调色板查表：256 项 × 4 字节（RGBA），一次 32 位写替代逐通道取调色板。
    /// 调色板项不足的索引写全零（与标量路径「跳过该像素保留画布底色」的语义一致，画布底色为透明全零）。</summary>
    private static byte[] BuildPaletteTable(ReadOnlySpan<byte> palette)
    {
        var table = new byte[256 * 4];
        for (var i = 0; i < 256; i++)
        {
            var entry = i * 4;
            if ((i * 3 + 2) < palette.Length)
            {
                table[entry] = palette[i * 3];
                table[entry + 1] = palette[i * 3 + 1];
                table[entry + 2] = palette[i * 3 + 2];
                table[entry + 3] = 255;
            }
        }

        return table;
    }

    private static int[] InterlacedRows(int height)
    {
        var order = new int[height];
        var index = 0;
        foreach (var (start, step) in new[] { (0, 8), (4, 8), (2, 4), (1, 2) })
        {
            for (var y = start; y < height; y += step) order[index++] = y;
        }

        return order;
    }

    private static bool SkipSubBlocks(ReadOnlySpan<byte> data, ref int position, out DecodeError error)
    {
        error = DecodeError.None;
        while (position < data.Length)
        {
            var size = data[position++];
            if (size == 0) return true;
            if (position + size > data.Length) { error = DecodeError.Truncated; return false; }
            position += size;
        }

        error = DecodeError.Truncated;
        return false;
    }

    /// <summary>收集 LZW 子块数据：池租借返回，<paramref name="length"/> 为有效字节数，调用方负责归还。
    /// 旧实现末尾再 ToArray 复制一份精确数组（整段压缩数据 0.8 B/px），此处直接交回池缓冲。</summary>
    private static byte[]? CollectSubBlocks(ReadOnlySpan<byte> data, ref int position, out int length, out DecodeError error)
    {
        error = DecodeError.None;
        length = 0;
        var total = 0;
        var scan = position;
        while (true)
        {
            if (scan >= data.Length) { error = DecodeError.Truncated; return null; }
            var size = data[scan++];
            if (size == 0) break;
            if (scan + size > data.Length) { error = DecodeError.Truncated; return null; }
            total += size;
            scan += size;
        }

        var buffer = BufferPool.Rent(Math.Max(1, total));
        var offset = 0;
        while (true)
        {
            var size = data[position++];
            if (size == 0) break;
            data.Slice(position, size).CopyTo(buffer.AsSpan(offset));
            offset += size;
            position += size;
        }

        length = total;
        return buffer;
    }
}

/// <summary>GIF LZW 解码（LSB 优先打包，码长随字典增长）。</summary>
internal static class LzwDecoder
{
    // LZW 的三张表固定 4096 项、与图像尺寸无关；原为每次解码 new 一次，共约 24 KB，
    // 占 GIF 解码分配基线（33,336 B）的主体。改进程级复用（单线程口径 C-13）。
    // 复用的安全依据：nextCode 每次从 endCode+1 递增，旧槽位只在被写之后才可能被读到。
    // BL-99：prefix(short)/suffix(byte)/first(byte) 三张分散表合并为 packed int 表
    // （bits 0-7 suffix、bits 8-15 first、bits 16-31 prefix），每符号字典写入由三次
    // 分散数组写（三个缓存行）降为一次；walk 链的 suffix 与 prefix 读合并为一次 load。
    [ThreadStatic] private static int[]? _sharedPacked;

    /// <summary>每码串长表（BL-100 同技术迁移到 GIF）：root 码长 1，新条目长 = prefix 长 + 1。供直达写预算倒写位置。</summary>
    [ThreadStatic] private static short[]? _sharedLengths;

    /// <summary>诊断：最近一次 LZW 解码耗时（ms），仅 <see cref="ProfileLzw"/> 为 true 时记录。</summary>
    internal static double LastLzwMs;

    /// <summary>诊断：最近一次索引平面到 RGBA 的展开耗时（ms），仅 <see cref="ProfileLzw"/> 为 true 时记录。</summary>
    internal static double LastExpandMs;

    /// <summary>诊断开关：是否记录 LZW 段耗时（供 GIF 解码段归因）。</summary>
    internal static bool ProfileLzw;

    /// <summary>诊断：LZW 段子拆分开关（恒 false；开启后每符号插桩，仅供 --kernel gif-lzw-split 归因用）。</summary>
    internal static bool ProfileSplit;

    /// <summary>诊断：LZW 段子拆分累计（ms）：位读取 / 链回溯 / 写出 / 字典与分支。</summary>
    internal static (double BitsMs, double WalkMs, double WriteMs, double DictMs) LastLzwSplit;

    public static bool TryDecode(ReadOnlySpan<byte> data, int minCodeSize, byte[] output, int outputLength, out DecodeError error)
    {
        long startTicks = ProfileLzw ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        var result = TryDecodeCore(data, minCodeSize, output, outputLength, out error);
        if (ProfileLzw) LastLzwMs = (System.Diagnostics.Stopwatch.GetTimestamp() - startTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        return result;
    }

    /// <summary>诊断：把计时戳差转成 ms（仅 <see cref="ProfileSplit"/> 为 true 时调用）。</summary>
    private static double SplitTick(long start) => (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;

    private static bool TryDecodeCore(ReadOnlySpan<byte> data, int minCodeSize, byte[] output, int outputLength, out DecodeError error)
    {
        error = DecodeError.None;
        var clearCode = 1 << minCodeSize;
        var endCode = clearCode + 1;
        var packed = _sharedPacked ??= new int[4096];
        var lengths = _sharedLengths ??= new short[4096];
        var nextCode = endCode + 1;
        var codeSize = minCodeSize + 1;

        for (var i = 0; i < clearCode; i++)
        {
            // 初始码：prefix = -1（0xFFFF 高位）、first = i、suffix = i
            packed[i] = unchecked((int)(0xFFFF0000u | (uint)(i << 8) | (uint)i));
            lengths[i] = 1; // root 码串长 1
        }

        var position = 0;
        var bitBuffer = 0UL;
        var bitCount = 0;
        var previous = -1;
        var written = 0;

        // 输出与字典表的逐字节访问改 ref 直读写（每段一次剩余空间判断，替代每字节边界检查）
        ref var outRef = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(output.AsSpan());
        ref var packedRef = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(packed.AsSpan());
        ref var lengthsRef = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(lengths.AsSpan());

        // 诊断开关每解码读一次（热循环内用本地副本，替代每符号 6 次静态字段读与分支）
        var prof = ProfileSplit;

        while (true)
        {
            var splitStamp = prof ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
            while (bitCount < codeSize)
            {
                if (position >= data.Length)
                {
                    if (written == outputLength) return true;
                    error = DecodeError.Truncated;
                    return false;
                }

                if (position + 4 <= data.Length)
                {
                    // GIF 码流无字节填充：4 字节整块读（LSB 优先），一次拼装替代逐字节
                    var chunk = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(position, 4));
                    bitBuffer |= (ulong)chunk << bitCount;
                    bitCount += 32;
                    position += 4;
                    continue;
                }

                bitBuffer |= (ulong)data[position++] << bitCount;
                bitCount += 8;
            }

            var code = (int)(bitBuffer & ((1UL << codeSize) - 1));
            bitBuffer >>= codeSize;
            bitCount -= codeSize;

            if (prof) { LastLzwSplit.BitsMs += SplitTick(splitStamp); splitStamp = System.Diagnostics.Stopwatch.GetTimestamp(); }

            if (code == clearCode)
            {
                nextCode = endCode + 1;
                codeSize = minCodeSize + 1;
                previous = -1;
                continue;
            }

            if (code == endCode) break;

            if (previous == -1)
            {
                if (code >= clearCode) { error = DecodeError.InvalidData; return false; }
                if (written >= outputLength) { error = DecodeError.InvalidData; return false; }
                System.Runtime.CompilerServices.Unsafe.Add(ref outRef, written++) = (byte)code;
                previous = code;
                continue;
            }

            int current;
            if (code < nextCode)
            {
                current = code;
            }
            else if (code == nextCode)
            {
                current = -1; // 新码：输出前一串 + 首字符
            }
            else
            {
                error = DecodeError.InvalidData;
                return false;
            }

            if (prof) { LastLzwSplit.DictMs += SplitTick(splitStamp); splitStamp = System.Diagnostics.Stopwatch.GetTimestamp(); }

            var chainWalk = current == -1 ? previous : code;
            var chainBytes = System.Runtime.CompilerServices.Unsafe.Add(ref lengthsRef, chainWalk);
            var totalBytes = current == -1 ? chainBytes + 1 : chainBytes;

            int firstChar;
            if (written + totalBytes <= outputLength)
            {
                // 直达写：lengths 表预算位置，walk 链一趟倒写到 output 尾部，省 stack 中转与逆拷贝
                var pos = written + chainBytes - 1;
                var w = chainWalk;
                while (w >= 0)
                {
                    var entry = System.Runtime.CompilerServices.Unsafe.Add(ref packedRef, w);
                    System.Runtime.CompilerServices.Unsafe.Add(ref outRef, pos--) = (byte)entry;
                    w = entry >> 16;
                }
                firstChar = System.Runtime.CompilerServices.Unsafe.Add(ref outRef, written);
                if (current == -1)
                {
                    System.Runtime.CompilerServices.Unsafe.Add(ref outRef, written + chainBytes) = (byte)firstChar;
                }
                written += totalBytes;
            }
            else
            {
                // 剩余空间放不下整条链（只可能来自截断流）：从 output 尾部倒写，放不下的
                // 链头部丢弃，与原 stack 路径逐字节截断的语义一致。链首字符仍要入字典：
                // walk 结束于 root，其 suffix 即链首字符（与 stack 路径 stack[size-1] 同值）。
                var pos = outputLength - 1;
                var w = chainWalk;
                var remaining = outputLength - written;
                firstChar = 0;
                while (w >= 0)
                {
                    var entry = System.Runtime.CompilerServices.Unsafe.Add(ref packedRef, w);
                    firstChar = (byte)entry;
                    if (remaining > 0)
                    {
                        System.Runtime.CompilerServices.Unsafe.Add(ref outRef, pos--) = (byte)entry;
                        remaining--;
                    }
                    w = entry >> 16;
                }
                written = outputLength;
                if (current == -1)
                {
                    // 新码还要多写一个首字符，已无空间
                    error = DecodeError.InvalidData;
                    return false;
                }
            }

            if (prof) { LastLzwSplit.WriteMs += SplitTick(splitStamp); splitStamp = System.Diagnostics.Stopwatch.GetTimestamp(); }
            if (nextCode < 4096)
            {
                // 新条目 = previous 串 + 当前串首字符：suffix = firstChar、first = first[previous]（一次读）、prefix = previous
                var prevEntry = System.Runtime.CompilerServices.Unsafe.Add(ref packedRef, previous);
                System.Runtime.CompilerServices.Unsafe.Add(ref packedRef, nextCode) =
                    (previous << 16) | (((prevEntry >> 8) & 0xFF) << 8) | firstChar;
                System.Runtime.CompilerServices.Unsafe.Add(ref lengthsRef, nextCode) =
                    (short)(System.Runtime.CompilerServices.Unsafe.Add(ref lengthsRef, previous) + 1);
                nextCode++;
                // 与编码端同相：字典条目数到达 2^codeSize 时切换码长（实测对照流按此规则可完整解码）
                if (nextCode == (1 << codeSize) && codeSize < 12) codeSize++;
            }

            previous = code;
            if (prof) { LastLzwSplit.DictMs += SplitTick(splitStamp); }
        }

        if (written != outputLength) { error = DecodeError.Incomplete; return false; }
        return true;
    }
}

/// <summary>GIF LZW 编码（LSB 优先打包）。</summary>
internal static class LzwEncoder
{
    private const int MaxCodes = 4096;
    private const int TableSlots = 8192; // 2× 最大码数，开放寻址负载 ≤0.5

    /// <summary>精确长度版（测试与探针用）：内部走池租借，返回裁剪后的独立数组。</summary>
    public static byte[] Encode(byte[] indices, int minCodeSize)
    {
        var buffer = Encode(indices.AsSpan(), minCodeSize, out var length);
        try
        {
            return buffer.AsSpan(0, length).ToArray();
        }
        finally
        {
            BufferPool.Return(buffer);
        }
    }

    /// <summary>池租借版（生产路径）：返回的缓冲由调用方用 BufferPool.Return 归还，<paramref name="length"/> 为有效字节数。</summary>
    internal static byte[] Encode(ReadOnlySpan<byte> indices, int minCodeSize, out int length)
    {
        length = 0;
        var clearCode = 1 << minCodeSize;
        var endCode = clearCode + 1;
        var allocStart = GifCodec.AllocNow();
        var output = BufferPool.Rent(indices.Length * 2 + 16);
        GifCodec.AllocMark("lzw-output", ref allocStart);
        var outputLength = 0;
        var bitBuffer = 0;
        var bitCount = 0;
        var codeSize = minCodeSize + 1;
        var nextCode = endCode + 1;
        // 开放寻址表替代 Dictionary<int,int>：每像素一次查找，Dictionary 的哈希与探测占 LZW 编码的大头
        var keys = System.Buffers.ArrayPool<int>.Shared.Rent(TableSlots);
        var values = System.Buffers.ArrayPool<int>.Shared.Rent(TableSlots);
        Array.Fill(keys, -1, 0, TableSlots);

        try
        {
            void WriteCode(int code)
            {
                bitBuffer |= code << bitCount;
                bitCount += codeSize;
                while (bitCount >= 8)
                {
                    output[outputLength++] = (byte)bitBuffer;
                    bitBuffer >>= 8;
                    bitCount -= 8;
                }
            }

            WriteCode(clearCode);

            // 字典访问保持 Span 索引：改成 ref 直读写实测更慢（13.91 → 14.92 ms），
            // 表长固定为 8192，JIT 已消除边界检查，ref 化只增加参数传递成本
            var current = indices.Length > 0 ? indices[0] : 0;
            for (var i = 1; i < indices.Length; i++)
            {
                var next = indices[i];
                var key = (current << 8) | next;
                // Knuth 乘法哈希（0x9E3779B1）取高 13 位：TableSlots = 8192
                var slot = (int)((uint)key * 0x9E3779B1u >> 19);
                var found = false;
                while (true)
                {
                    var existing = keys[slot];
                    if (existing == key)
                    {
                        current = values[slot];
                        found = true;
                        break;
                    }

                    if (existing < 0) break;
                    slot = (slot + 1) & (TableSlots - 1);
                }

                if (found) continue;

                WriteCode(current);
                if (nextCode < MaxCodes)
                {
                    keys[slot] = key;
                    values[slot] = nextCode++;
                    // 编码端字典比解码端多一条，故在 2^codeSize + 1 处切档；解码端在 2^codeSize 处切档
                    if (nextCode == (1 << codeSize) + 1 && codeSize < 12) codeSize++;
                }
                else
                {
                    WriteCode(clearCode);
                    Array.Fill(keys, -1, 0, TableSlots);
                    nextCode = endCode + 1;
                    codeSize = minCodeSize + 1;
                }

                current = next;
            }

            if (indices.Length > 0) WriteCode(current);
            WriteCode(endCode);
            if (bitCount > 0) output[outputLength++] = (byte)bitBuffer;
            GifCodec.AllocMark("lzw-rest", ref allocStart);
            length = outputLength;
            return output;
        }
        catch
        {
            BufferPool.Return(output);
            throw;
        }
        finally
        {
            System.Buffers.ArrayPool<int>.Shared.Return(keys);
            System.Buffers.ArrayPool<int>.Shared.Return(values);
        }
    }
}

/// <summary>中位切分量化（ADR-GIF-QUANT）：唯一色统计 + 盒子切分 + 5-5-5 映射缓存。</summary>
internal static class Quantizer
{
    public static (byte R, byte G, byte B)[] Build(ReadOnlySpan<byte> rgba, int width, int height, int stride, int maxColors, bool transparency, Span<byte> indices, out int usedColors)
    {
        // 精确颜色统计（≤ ExactColorLimit 时保持「唯一色往返无损」）；超过阈值切 5-5-5 直方图，
        // 把 MedianCut 的输入规模从「唯一色数」压到 ≤ 32768（WhiteNoise 的 207 万色降到 3 万级）。
        // 阈值取 5-5-5 桶数上限（32768）：唯一色少于该值时，精确路径的输入规模本来就小于
        // 直方图路径，切换只会变慢（实测 Gradient 唯一色约数千，切 4096 后反而慢 40%）。
        const int ExactColorLimit = 32768;
        var hasTransparent = false;
        var allocStart = GifCodec.AllocNow();
        var phaseWatch = System.Diagnostics.Stopwatch.StartNew();

        // 少色快速路径：先扫前 4096 个不透明像素探测唯一色。若 ≤ FastPathColors，
        // 全量改用线性小表（无哈希），省掉每像素一次 Dictionary 操作。
        // 依据：TextLike 类语料只有 2 色，量化 20 ms 里统计 8.6 + 映射 10.8 全是哈希开销。
        const int FastPathColors = 16;
        var probeUnique = new int[FastPathColors];
        var probeCount = 0;
        var probeOverflow = false;
        var probeLimit = Math.Min(width * height, 4096);
        for (var p = 0; p < probeLimit && !probeOverflow; p++)
        {
            var offset = p * 4;
            if (transparency && rgba[offset + 3] < 128) continue;
            var key = rgba[offset] << 16 | rgba[offset + 1] << 8 | rgba[offset + 2];
            var found = false;
            for (var q = 0; q < probeCount; q++)
            {
                if (probeUnique[q] == key) { found = true; break; }
            }

            if (found) continue;
            if (probeCount >= FastPathColors) { probeOverflow = true; break; }
            probeUnique[probeCount++] = key;
        }

        if (!probeOverflow)
        {
            // 全量确认并统计：线性小表，最多 16 项
            Span<int> keys = stackalloc int[FastPathColors];
            Span<int> countsFast = stackalloc int[FastPathColors];
            var unique = 0;
            var overflow = false;
            for (var y = 0; y < height && !overflow; y++)
            {
                var row = rgba.Slice(y * stride, width * 4);
                ref var rowRef = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(row);
                for (var x = 0; x < width; x++)
                {
                    var offset = x * 4;
                    if (transparency && row[offset + 3] < 128)
                    {
                        hasTransparent = true;
                        continue;
                    }

                    // key 取内存序（R 在低字节），一次 32 位读取代三次带边界检查的字节读；
                    // 该 key 只在快速路径内部用于相等比较，调色板顺序由插入序决定，产物不受影响
                    var key = (int)(System.Runtime.CompilerServices.Unsafe.ReadUnaligned<uint>(
                        ref System.Runtime.CompilerServices.Unsafe.Add(ref rowRef, offset)) & 0xFFFFFFu);
                    var slot = -1;
                    for (var q = 0; q < unique; q++)
                    {
                        if (keys[q] == key) { slot = q; break; }
                    }

                    if (slot < 0)
                    {
                        if (unique >= FastPathColors) { overflow = true; break; }
                        slot = unique++;
                        keys[slot] = key;
                    }

                    countsFast[slot]++;
                }
            }

            if (!overflow)
            {
                var fastPalette = new (byte R, byte G, byte B)[unique];
                for (var i = 0; i < unique; i++)
                {
                    fastPalette[i] = ((byte)keys[i], (byte)(keys[i] >> 8), (byte)(keys[i] >> 16));
                }

                for (var y = 0; y < height; y++)
                {
                    var row = rgba.Slice(y * stride, width * 4);
                    ref var rowRef = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(row);
                    var indexRow = y * width;
                    for (var x = 0; x < width; x++)
                    {
                        var offset = x * 4;
                        if (transparency && row[offset + 3] < 128)
                        {
                            indices[indexRow + x] = (byte)unique;
                            continue;
                        }

                        var key = (int)(System.Runtime.CompilerServices.Unsafe.ReadUnaligned<uint>(
                            ref System.Runtime.CompilerServices.Unsafe.Add(ref rowRef, offset)) & 0xFFFFFFu);
                        var slot = 0;
                        for (var q = 0; q < unique; q++)
                        {
                            if (keys[q] == key) { slot = q; break; }
                        }

                        indices[indexRow + x] = (byte)slot;
                    }
                }

                phaseWatch.Stop();
                if (GifCodec.PhaseTrace)
                {
                    GifCodec.QuantizeDiag = (false, unique);
                    GifCodec.QuantizeBreakdown = (0, 0, phaseWatch.Elapsed.TotalMilliseconds);
                }

                usedColors = unique;
                GifCodec.AllocMark("q-fast", ref allocStart);
                return fastPalette;
            }
        }

        // 精确统计改开放寻址表（2×上限槽位，负载 ≤0.5），替代 Dictionary 的逐项扩容；
        // scanOrder 记录插入顺序，复现 Dictionary 枚举顺序，MedianCut 输入顺序与产物字节不变。
        const int ScanSlots = 1 << 16;
        (byte R, byte G, byte B)[] palette;
        var useHistogram = false;
        var histogramMs = 0.0;
        var scanKeys = System.Buffers.ArrayPool<int>.Shared.Rent(ScanSlots);
        var scanCounts = System.Buffers.ArrayPool<int>.Shared.Rent(ScanSlots);
        var scanOrder = System.Buffers.ArrayPool<int>.Shared.Rent(ExactColorLimit + 1);
        var histogram = System.Buffers.ArrayPool<int>.Shared.Rent(32768);
        try
        {
            Array.Fill(scanKeys, -1, 0, ScanSlots);
            Array.Clear(histogram, 0, 32768);
            var scanUnique = 0;

            for (var y = 0; y < height; y++)
            {
                var row = rgba.Slice(y * stride, width * 4);
                for (var x = 0; x < width; x++)
                {
                    var offset = x * 4;
                    if (transparency && row[offset + 3] < 128)
                    {
                        hasTransparent = true;
                        continue;
                    }

                    var r = row[offset];
                    var g = row[offset + 1];
                    var b = row[offset + 2];
                    if (!useHistogram)
                    {
                        var key = r << 16 | g << 8 | b;
                        var slot = (int)((uint)key * 0x9E3779B1u >> 16) & (ScanSlots - 1);
                        while (true)
                        {
                            var existing = scanKeys[slot];
                            if (existing == key)
                            {
                                scanCounts[slot]++;
                                break;
                            }

                            if (existing < 0)
                            {
                                scanKeys[slot] = key;
                                scanCounts[slot] = 1;
                                scanOrder[scanUnique++] = slot;
                                break;
                            }

                            slot = (slot + 1) & (ScanSlots - 1);
                        }

                        if (scanUnique > ExactColorLimit)
                        {
                            // 越界：按插入顺序把精确计数并入 5-5-5 直方图，后续走桶统计
                            for (var i = 0; i < scanUnique; i++)
                            {
                                var s = scanOrder[i];
                                var k = scanKeys[s];
                                var bin = (((k >> 16) & 0xFF) >> 3) << 10 | (((k >> 8) & 0xFF) >> 3) << 5 | ((k & 0xFF) >> 3);
                                histogram[bin] += scanCounts[s];
                            }

                            useHistogram = true;
                        }
                    }
                    else
                    {
                        histogram[(r >> 3) << 10 | (g >> 3) << 5 | (b >> 3)]++;
                    }
                }
            }

            phaseWatch.Stop();
            histogramMs = phaseWatch.Elapsed.TotalMilliseconds;
            GifCodec.AllocMark("q-scan", ref allocStart);
            phaseWatch.Restart();
            if (GifCodec.PhaseTrace)
            {
                GifCodec.QuantizeDiag = (useHistogram, useHistogram ? 0 : scanUnique);
            }

            if (useHistogram)
            {
                var filled = 0;
                for (var bin = 0; bin < 32768; bin++)
                {
                    if (histogram[bin] != 0) filled++;
                }

                // 颜色表用两条 int 数组承接（8 B/元素，池租借）；scanOrder 复用为索引序列（容量 ≥ 32769）
                var colorKeys = System.Buffers.ArrayPool<int>.Shared.Rent(Math.Max(1, filled));
                var colorCounts = System.Buffers.ArrayPool<int>.Shared.Rent(Math.Max(1, filled));
                try
                {
                    var next = 0;
                    for (var bin = 0; bin < 32768; bin++)
                    {
                        var count = histogram[bin];
                        if (count == 0) continue;
                        // 5-5-5 桶中心代表色（±4 偏差），与映射阶段使用的同一量化网格一致
                        var r = (byte)((((bin >> 10) & 31) << 3) | 4);
                        var g = (byte)((((bin >> 5) & 31) << 3) | 4);
                        var b = (byte)(((bin & 31) << 3) | 4);
                        colorKeys[next] = r << 16 | g << 8 | b;
                        colorCounts[next] = count;
                        scanOrder[next] = next;
                        next++;
                    }

                    palette = MedianCut(colorKeys, colorCounts, scanOrder, filled, maxColors);
                }
                finally
                {
                    System.Buffers.ArrayPool<int>.Shared.Return(colorKeys);
                    System.Buffers.ArrayPool<int>.Shared.Return(colorCounts);
                }
            }
            else
            {
                // 精确路径：scanOrder 已是插入序的槽位索引，直接作为排序序列（零复制）
                palette = MedianCut(scanKeys, scanCounts, scanOrder, scanUnique, maxColors);
            }
        }
        finally
        {
            System.Buffers.ArrayPool<int>.Shared.Return(scanKeys);
            System.Buffers.ArrayPool<int>.Shared.Return(scanCounts);
            System.Buffers.ArrayPool<int>.Shared.Return(scanOrder);
            System.Buffers.ArrayPool<int>.Shared.Return(histogram);
        }

        GifCodec.AllocMark("q-colors", ref allocStart);
        phaseWatch.Stop();
        var medianCutMs = phaseWatch.Elapsed.TotalMilliseconds;
        phaseWatch.Restart();

        // 精确颜色直映射（唯一色 ≤ 调色板容量时往返无损），其余走 5-5-5 缓存。
        // 走 5-5-5 直方图路径时唯一色必然远超调色板容量，跳过精确字典以省一次逐像素查找。
        var exact = useHistogram ? [] : new Dictionary<int, byte>(palette.Length);
        if (!useHistogram)
        {
            for (var i = 0; i < palette.Length; i++)
            {
                var key = palette[i].R << 16 | palette[i].G << 8 | palette[i].B;
                exact.TryAdd(key, (byte)i);
            }
        }

        var cache = System.Buffers.ArrayPool<int>.Shared.Rent(32768);
        Array.Fill(cache, -1, 0, 32768);
        _ = hasTransparent;

        for (var y = 0; y < height; y++)
        {
            var row = rgba.Slice(y * stride, width * 4);
            for (var x = 0; x < width; x++)
            {
                var offset = x * 4;
                if (transparency && row[offset + 3] < 128)
                {
                    indices[y * width + x] = (byte)palette.Length; // 透明索引紧随调色板
                    continue;
                }

                if (exact.TryGetValue(row[offset] << 16 | row[offset + 1] << 8 | row[offset + 2], out var exactIndex))
                {
                    indices[y * width + x] = exactIndex;
                    continue;
                }

                var key = (row[offset] >> 3) << 10 | (row[offset + 1] >> 3) << 5 | (row[offset + 2] >> 3);
                var cached = cache[key];
                if (cached < 0)
                {
                    cached = Nearest(palette, row[offset], row[offset + 1], row[offset + 2]);
                    cache[key] = cached;
                }

                indices[y * width + x] = (byte)cached;
            }
        }

        phaseWatch.Stop();
        if (GifCodec.PhaseTrace)
        {
            GifCodec.QuantizeBreakdown = (histogramMs, medianCutMs, phaseWatch.Elapsed.TotalMilliseconds);
        }

        usedColors = palette.Length;
        GifCodec.AllocMark("q-map", ref allocStart);
        System.Buffers.ArrayPool<int>.Shared.Return(cache);
        return palette;
    }

    private static (byte R, byte G, byte B)[] MedianCut(int[] keys, int[] counts, int[] order, int count, int maxColors)
    {
        if (count == 0) return [(0, 0, 0)];

        // 中位切分在索引序列上就地完成：keys/counts 两条池租借数组存元素（8 B/元素，替代旧的
        // 16 B/元素结构数组 + 每次分裂 Take/Skip 复制），order 是待排序的索引序列。
        // 等价性：比较结果序列与旧实现相同（同一通道值比较），Array.Sort 区间共用同一 introsort，
        // 排列与切分点随之一致（产物 sha256 已逐语料核对）。
        var boxes = new List<(int Start, int Count)>(maxColors) { (0, count) };
        while (boxes.Count < maxColors)
        {
            var target = -1;
            var bestRange = 0;
            var bestChannel = 0;
            for (var i = 0; i < boxes.Count; i++)
            {
                var (range, channel) = LargestRange(keys, order, boxes[i].Start, boxes[i].Count);
                if (range > bestRange && boxes[i].Count > 1)
                {
                    bestRange = range;
                    bestChannel = channel;
                    target = i;
                }
            }

            if (target < 0) break;

            var (start, length) = boxes[target];
            Array.Sort(order, start, length, Comparer<int>.Create(
                (a, b) => ChannelOf(keys[a], bestChannel).CompareTo(ChannelOf(keys[b], bestChannel))));
            var mid = length / 2;
            if (mid == 0 || mid == length) break;
            boxes[target] = (start, mid);
            boxes.Add((start + mid, length - mid));
        }

        var palette = new (byte R, byte G, byte B)[boxes.Count];
        for (var i = 0; i < boxes.Count; i++)
        {
            var (start, length) = boxes[i];
            long r = 0, g = 0, b = 0, total = 0;
            for (var j = start; j < start + length; j++)
            {
                var index = order[j];
                var key = keys[index];
                var weight = counts[index];
                r += (long)((key >> 16) & 0xFF) * weight;
                g += (long)((key >> 8) & 0xFF) * weight;
                b += (long)(key & 0xFF) * weight;
                total += weight;
            }

            palette[i] = total == 0 ? ((byte)0, (byte)0, (byte)0) : ((byte)(r / total), (byte)(g / total), (byte)(b / total));
        }

        return palette;
    }

    private static (int Range, int Channel) LargestRange(int[] keys, int[] order, int start, int count)
    {
        byte minR = 255, minG = 255, minB = 255, maxR = 0, maxG = 0, maxB = 0;
        for (var j = start; j < start + count; j++)
        {
            var key = keys[order[j]];
            var r = (byte)(key >> 16);
            var g = (byte)(key >> 8);
            var b = (byte)key;
            if (r < minR) minR = r;
            if (r > maxR) maxR = r;
            if (g < minG) minG = g;
            if (g > maxG) maxG = g;
            if (b < minB) minB = b;
            if (b > maxB) maxB = b;
        }

        var rangeR = maxR - minR;
        var rangeG = maxG - minG;
        var rangeB = maxB - minB;
        var best = Math.Max(rangeR, Math.Max(rangeG, rangeB));
        return best == rangeR ? (best, 0) : best == rangeG ? (best, 1) : (best, 2);
    }

    private static int ChannelOf(int key, int channel) =>
        channel == 0 ? (key >> 16) & 0xFF : channel == 1 ? (key >> 8) & 0xFF : key & 0xFF;

    private static int Nearest((byte R, byte G, byte B)[] palette, byte r, byte g, byte b)
    {
        var best = 0;
        var bestDistance = int.MaxValue;
        for (var i = 0; i < palette.Length; i++)
        {
            var dr = palette[i].R - r;
            var dg = palette[i].G - g;
            var db = palette[i].B - b;
            var distance = dr * dr + dg * dg + db * db;
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = i;
            }
        }

        return best;
    }
}
