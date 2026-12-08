// PNG 编码（T-M2-07）：逐行自适应滤波（ADR-PNG-FILTER）+ BCL zlib（ADR-006）+ 两段式输出。
using System.Buffers;
using System.IO.Compression;
using ImgCs.Codecs.Png.Kernels;
using ImgCs.Core;
using ImgCs.Primitives.Memory;
using ImgCs.Core.Pixels;
using ImgCs.Primitives.Pixels;

namespace ImgCs.Codecs.Png;

internal static partial class PngCodec
{
    /// <summary>编码三段耗时（诊断用）：色彩扫描 / 行构建与滤波 / zlib 压缩，供段归因探针读取。按线程隔离。</summary>
    [ThreadStatic] internal static (double ScanMs, double FilterMs, double CompressMs) LastPhaseMs;

    /// <summary>
    /// T-F07：编码顶层缓冲的局部池。共享两级池最高 16 MB 档，4K PNG 上界 63.3 MiB（3840×2160
    /// RGBA8，raw×2 上界）落入直分配、每轮新分配。局部池 64 MiB × 2 块覆盖 4K；超过上限的
    /// 请求直分配并计入溢出（不计入共享池 ADR-003 档位表，无需裁决）。
    /// </summary>
    private static readonly ArrayPool<byte> LargePool = ArrayPool<byte>.Create(64 << 20, 2);

    private static long _largePoolOverflow;

    /// <summary>局部池溢出计数（超过 64 MiB 上限、走了直分配的请求数；测试用）。</summary>
    internal static long LargePoolOverflow => Interlocked.Read(ref _largePoolOverflow);

    internal static byte[] RentLarge(int size)
    {
        if (size > 64 << 20)
        {
            Interlocked.Increment(ref _largePoolOverflow);
            return new byte[size];
        }

        return LargePool.Rent(size);
    }

    public static int GetMaxEncodedSize(int width, int height)
    {
        // 滤波后原始字节 × 2：DEFLATE 动态 Huffman 对不可压缩数据的 literal 最深 15 bit（≈1.875×膨胀），
        // 旧公式 raw+常数 在白噪声语料下实测产物超界（10.37 MB > 8.29 MB 上界），靠池桶对齐掩盖。
        var raw = (long)height * (width * 4 + 1);
        return (int)Math.Min(int.MaxValue, raw * 2 + 8 + 25 + 12 + 12 + 12 + 1024 + 768);
    }

    public static bool TryEncode(in EncodeRequest<PngEncodeOptions> request, out EncodeResult result)
    {
        if (!request.TryPrepare(out var error))
        {
            result = EncodeResult.Failure(error);
            return false;
        }

        var encoded = EncodeCore(in request, out var bytesWritten, out error, out var warnings);
        result = new EncodeResult(bytesWritten, error, warnings);
        return encoded;
    }

    private static bool EncodeCore(in EncodeRequest<PngEncodeOptions> request, out int bytesWritten, out EncodeError error, out EncodeWarning warnings)
    {
        bytesWritten = 0;
        error = EncodeError.None;
        warnings = EncodeWarning.None;
        var rgba = request.Source.Pixels;
        var width = request.Source.Width;
        var height = request.Source.Height;
        var sourceStride = request.Source.Stride;
        var options = request.Options;
        var zlibLevel = options.CompressionLevel == PngCompressionLevel.Best
            ? CompressionLevel.SmallestSize
            : CompressionLevel.Optimal;
        var destination = request.Destination;

        var timing = Diagnostics.Timing;
        var scanWatch = timing ? System.Diagnostics.Stopwatch.StartNew() : null;
        var format = ChooseColorType(rgba, width, height, sourceStride, options, request.Source.SourceFormat);
        scanWatch?.Stop();
        if (format.ColorType < 0)
        {
            error = EncodeError.CannotEncode;
            return false;
        }

        var metadata = MetadataWriter.ApplyPolicy(options.Metadata, options.MetadataPolicy, out warnings);
        var bound = GetMaxEncodedSize(width, height) + (int)PngMetadataWriter.GetOverhead(metadata);
        // 16 位源的滤波后原始字节是 8 位的两倍（ADR-035，IR-11）；公开上界接口不含位深参数，
        // 调用方按 GetMaxEncodedSize 分配时由 BufferTooSmall 回填值二次分配。
        if (format.BitDepth == 16) bound *= 2;
        var buffer = RentLarge(bound);
        try
        {
            var written = Encode(rgba, width, height, sourceStride, format, timing ? scanWatch!.Elapsed.TotalMilliseconds : 0, zlibLevel, buffer, metadata, out var writeWarnings, request.Source.SourceFormat);
            warnings |= writeWarnings;

            if (!EncodeDestinationGuard.Ensure(destination, written, out bytesWritten, out error)) return false;

            buffer.AsSpan(0, written).CopyTo(destination);
            return true;
        }
        finally
        {
            LargePool.Return(buffer);
        }
    }

    private static int Encode(ReadOnlySpan<byte> rgba, int width, int height, int sourceStride, ChosenFormat format, double scanMs, CompressionLevel zlibLevel, byte[] destination, ImageMetadata metadata, out EncodeWarning warnings, PixelFormat sourceFormat = PixelFormat.Rgba32)
    {
        warnings = EncodeWarning.None;
        var timing = Diagnostics.Timing;
        var colorType = format.ColorType;
        var channels = colorType switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, 6 => 4, _ => 4 };
        var rowBytes = (width * channels * format.BitDepth + 7) / 8;
        // 滤波字节差基准（PNG 规范）：位深不足 8 位的索引行按单字节算，16 位按每样本 2 字节。
        var filterUnit = format.BitDepth < 8 ? 1 : channels * (format.BitDepth / 8);
        var rawBytes = (rowBytes + 1) * height;
        // T-F06：滤波后 raw 走两级池（1920×1080 RGBA 8.3 MB 命中 16 MB 档，跨调用复用）；
        // 四行缓冲（previous/current/bestRow/spareRow）合并为一次租借，不再每帧四次新建。
        var raw = RentLarge(rawBytes);
        var rows = BufferPool.Rent(rowBytes * 4);
        byte[]? compressed = null;

        try
        {
            var filterWatch = timing ? System.Diagnostics.Stopwatch.StartNew() : null;
            var previous = rows.AsSpan(0, rowBytes);
            var current = rows.AsSpan(rowBytes, rowBytes);
            // 两个候选缓冲轮换：胜出者原地保留，落选者作为下一轮的写入目标，省掉旧实现「重做一遍」
            // 的整行重复滤波（每行原为 6 遍，现为 5 遍）。
            Span<byte> bestRow = rows.AsSpan(rowBytes * 2, rowBytes);
            Span<byte> spareRow = rows.AsSpan(rowBytes * 3, rowBytes);
            // 池块是脏的：首行的 Up/Paeth 预测要求上一行为全零（原 new byte[] 的初值）。
            previous.Clear();

            var rawOffset = 0;
            var sourceBpp = format.BitDepth == 16 ? ImgCs.Primitives.Pixels.PixelFormatInfo.BytesPerPixel(sourceFormat) : 4;
            for (var y = 0; y < height; y++)
            {
                var row = rgba.Slice(y * sourceStride, width * sourceBpp);
                if (format.BitDepth == 16) BuildRow16(row, format, width, current, sourceFormat);
                else BuildRow(row, format, width, current, y);

                var bestFilter = 0;
                long bestScore = long.MaxValue;
                for (var filter = 0; filter <= 4; filter++)
                {
                    var score = RowFilter.Apply(filter, filterUnit, current, previous, spareRow);
                    if (score < bestScore)
                    {
                        bestScore = score;
                        bestFilter = filter;
                        var swap = bestRow;
                        bestRow = spareRow;
                        spareRow = swap;
                    }
                }

                raw[rawOffset++] = (byte)bestFilter;
                bestRow.CopyTo(raw.AsSpan(rawOffset, rowBytes));
                rawOffset += rowBytes;
                current.CopyTo(previous); // 下一行的 Up/Paeth 预测要用未滤波的原始行
            }

            filterWatch?.Stop();
            var position = 0;
            WriteSignature(destination);
            position = 8;
            position = WriteIhdr(destination, position, width, height, colorType, format.BitDepth);
            if (!metadata.IsEmpty) position = PngMetadataWriter.Write(destination, position, metadata, out warnings);
            if (format.Palette is not null) position = WritePalette(destination, position, format.Palette);
            if (format.Transparency is not null && colorType == 3) position = WriteChunk(destination, position, 0x74524E53, format.Transparency);

            // IDAT 零拷贝：先把头就位，让 zlib 直接写进数据区，压完再回填长度与 CRC。
            // 原形态是「压进池缓冲 → 拷进这里 → 再被 TryEncode 拷进调用方缓冲」，8.3 MB 走两遍。
            var compressWatch = timing ? System.Diagnostics.Stopwatch.StartNew() : null;
            var idatStart = position;
            var idatDataStart = position + 8;
            // 预留 IEND 的 12 字节
            var idatCapacity = destination.Length - idatDataStart - 12;
            int compressedLength;
            if (idatCapacity > 0 &&
                ZlibCompressor.TryCompressTo(raw.AsSpan(0, rawBytes), destination, idatDataStart, idatCapacity, out compressedLength, zlibLevel))
            {
                position = WriteIdatHeaderAndCrc(destination, idatStart, compressedLength);
            }
            else
            {
                // 回退：目标容量不足或 zlib 需要更多空间时，压进池缓冲再整块写（覆盖同一起点）
                compressed = Compress(raw.AsSpan(0, rawBytes), out compressedLength, zlibLevel);
                position = WriteChunk(destination, position, 0x49444154, compressed.AsSpan(0, compressedLength));
            }

            compressWatch?.Stop();
            if (timing) LastPhaseMs = (scanMs, filterWatch!.Elapsed.TotalMilliseconds, compressWatch!.Elapsed.TotalMilliseconds);
            position = WriteChunk(destination, position, 0x49454E44, []);
            return position;
        }
        finally
        {
            LargePool.Return(raw);
            BufferPool.Return(rows);
            if (compressed is not null) BufferPool.Return(compressed);
        }
    }

    private static void BuildRow(ReadOnlySpan<byte> rgba, ChosenFormat format, int width, Span<byte> row, int y)
    {
        switch (format.ColorType)
        {
            case 0: // 灰度：取每像素 R 通道
                PixelOps.RgbaToGray(rgba, width * 4, row, width, width, 1);
                break;

            case 2: // RGB：丢 alpha 通道
                PixelOps.RgbaToRgb(rgba, width * 4, row, width * 3, width, 1);
                break;

            case 3: // 调色板索引（位深不足 8 时 MSB 优先位打包）
                var bits = format.BitDepth;
                if (bits < 8) row[..((width * bits + 7) / 8)].Clear(); // 位打包用 |= 累积，先清零
                for (var x = 0; x < width; x++)
                {
                    var r = rgba[x * 4];
                    var g = rgba[x * 4 + 1];
                    var b = rgba[x * 4 + 2];
                    var a = rgba[x * 4 + 3];
                    var index = format.Indices is not null
                        ? format.Indices[y * width + x]
                        : format.ColorMap![(uint)(r << 24 | g << 16 | b << 8 | a)];
                    if (bits == 8)
                    {
                        row[x] = (byte)index;
                    }
                    else
                    {
                        var bitOffset = x * bits;
                        row[bitOffset >> 3] |= (byte)(index << (8 - bits - (bitOffset & 7)));
                    }
                }

                break;

            case 4: // 灰度 + Alpha
                for (var x = 0; x < width; x++)
                {
                    row[x * 2] = rgba[x * 4];
                    row[x * 2 + 1] = rgba[x * 4 + 3];
                }

                break;

            default: // RGBA：整行直拷（旧实现逐像素 4 字节拷贝）
                rgba[..(width * 4)].CopyTo(row);
                break;
        }
    }

    internal readonly record struct ChosenFormat(int ColorType, int BitDepth, byte[]? Palette, byte[]? Transparency, Dictionary<uint, int>? ColorMap, byte[]? Indices = null);
    /// <summary>索引位深按色数收窄：2/4/16/256 色对 1/2/4/8 位（PNG 规范 colorType 3 的合法档）。</summary>
    private static int PaletteBitDepth(int colorCount) =>
        colorCount <= 2 ? 1 : colorCount <= 4 ? 2 : colorCount <= 16 ? 4 : 8;

    /// <summary>由色表构建 PLTE / tRNS 与颜色到索引的映射。</summary>
    private static ChosenFormat BuildPaletteFormat(Dictionary<uint, int> colorMap)
    {
        var count = colorMap.Count;
        var plte = new byte[count * 3];
        var hasAlpha = false;
        foreach (var (key, index) in colorMap)
        {
            plte[index * 3] = (byte)(key >> 24);
            plte[index * 3 + 1] = (byte)(key >> 16);
            plte[index * 3 + 2] = (byte)(key >> 8);
            if ((byte)key != 255) hasAlpha = true;
        }

        byte[]? trns = null;
        if (hasAlpha)
        {
            trns = new byte[count];
            foreach (var (key, index) in colorMap) trns[index] = (byte)key;
        }

        return new ChosenFormat(3, PaletteBitDepth(count), plte, trns, colorMap);
    }

    /// <summary>有损调色板：含透明时走透明索引路径（IR-14），全不透明走 Wu 量化（ADR-016）。</summary>
    private static bool TryBuildLossyPalette(ReadOnlySpan<byte> rgba, int width, int height, int stride, PngEncodeOptions options, out ChosenFormat format)
    {
        format = default;
        if (TryBuildLossyPaletteWithAlpha(rgba, width, height, stride, options, out format)) return true;

        if (WuQuantizer.Build(rgba, width, height, stride, options.PaletteColors, options.Dither, out var quantized) != QuantizeStatus.Ok)
        {
            return false;
        }

        format = new ChosenFormat(3, PaletteBitDepth(quantized.ColorCount), quantized.Palette, null, null, quantized.Indices);
        return true;
    }

    private static ChosenFormat ChooseColorType(ReadOnlySpan<byte> rgba, int width, int height, int stride, PngEncodeOptions options, PixelFormat sourceFormat = PixelFormat.Rgba32)
    {
        // 16 位源（ADR-035，IR-11）：按源布局直选 16 位 color type；有损调色板不适用于 16 位源。
        if (ImgCs.Primitives.Pixels.PixelFormatInfo.Is16Bit(sourceFormat)) return ChooseColorType16(sourceFormat, options);

        // 有损调色板（默认关闭）：Wu 量化生成调色板与索引，只支持全不透明输入。
        // 输入含透明像素时放弃有损路径，落回下面的 Auto/显式形态，保持可编码。
        if (options.PaletteColors is >= 2 and <= 256 &&
            TryBuildLossyPalette(rgba, width, height, stride, options, out var lossy))
        {
            return lossy;
        }

        if (options.ColorType == PngColorType.Palette)
        {
            var explicitMap = new Dictionary<uint, int>();
            for (var y = 0; y < height; y++)
            {
                var row = rgba.Slice(y * stride, width * 4);
                for (var x = 0; x < width; x++)
                {
                    var key = (uint)(row[x * 4] << 24 | row[x * 4 + 1] << 16 | row[x * 4 + 2] << 8 | row[x * 4 + 3]);
                    if (explicitMap.TryAdd(key, explicitMap.Count) && explicitMap.Count > 256) return new ChosenFormat(-1, 8, null, null, null);
                }
            }

            return BuildPaletteFormat(explicitMap);
        }

        // 单遍扫描：不透明/灰度标志与色表并行收集（色数超 256 即放弃色表；三信号全失效即停）
        bool opaque = true;
        bool gray = true;
        Dictionary<uint, int>? map = new();
        for (var y = 0; y < height && (opaque || gray || map is not null); y++)
        {
            var row = rgba.Slice(y * stride, width * 4);
            for (var x = 0; x < width; x++)
            {
                if (row[x * 4 + 3] != 255) opaque = false;
                if (row[x * 4] != row[x * 4 + 1] || row[x * 4] != row[x * 4 + 2]) gray = false;
                if (map is not null)
                {
                    var key = (uint)(row[x * 4] << 24 | row[x * 4 + 1] << 16 | row[x * 4 + 2] << 8 | row[x * 4 + 3]);
                    if (!map.ContainsKey(key))
                    {
                        map[key] = map.Count;
                        if (map.Count > 256) map = null; // 超出调色板容量，退回直色形态
                    }
                }

                if (!opaque && !gray && map is null) break;
            }
        }

        var requested = options.ColorType;
        if (requested == PngColorType.Auto)
        {
            // 「最小可逆形态」按每像素位数裁决：调色板位深严格小于直色候选才切换
            // （灰度 8 位对调色板 8 位相等时保持灰度，省 PLTE 块）
            if (map is not null && PaletteBitDepth(map.Count) < (gray && opaque ? 1 : opaque ? 3 : 4) * 8)
            {
                return BuildPaletteFormat(map);
            }

            if (opaque && gray) return new ChosenFormat(0, 8, null, null, null);
            return new ChosenFormat(opaque ? 2 : 6, 8, null, null, null);
        }

        return requested switch
        {
            PngColorType.Grayscale => new ChosenFormat(0, 8, null, null, null),
            PngColorType.Rgb => new ChosenFormat(2, 8, null, null, null),
            PngColorType.Rgba => new ChosenFormat(6, 8, null, null, null),
            PngColorType.GrayAlpha => new ChosenFormat(4, 8, null, null, null),
            _ => new ChosenFormat(-1, 8, null, null, null),
        };
    }

    private static byte[] Compress(ReadOnlySpan<byte> raw, out int length, CompressionLevel level)
    {
        return ZlibCompressor.Compress(raw, out length, level);
    }

    private static void WriteSignature(Span<byte> destination)
    {
        ReadOnlySpan<byte> signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        signature.CopyTo(destination);
    }

    private static int WriteIhdr(Span<byte> destination, int position, int width, int height, int colorType, int bitDepth)
    {
        Span<byte> payload = stackalloc byte[13];
        payload[0] = (byte)(width >> 24);
        payload[1] = (byte)(width >> 16);
        payload[2] = (byte)(width >> 8);
        payload[3] = (byte)width;
        payload[4] = (byte)(height >> 24);
        payload[5] = (byte)(height >> 16);
        payload[6] = (byte)(height >> 8);
        payload[7] = (byte)height;
        payload[8] = (byte)bitDepth;
        payload[9] = (byte)colorType;
        payload[10] = 0;          // 压缩方法
        payload[11] = 0;          // 滤波方法
        payload[12] = 0;          // 无交错
        return WriteChunk(destination, position, 0x49484452, payload);
    }

    private static int WritePalette(Span<byte> destination, int position, byte[] palette) =>
        WriteChunk(destination, position, 0x504C5445, palette);

    /// <summary>
    /// IDAT 的「数据已在 <paramref name="position"/>+8 就位」形态：写长度与类型，按就位数据算 CRC。
    /// 供零拷贝路径回填；与 <see cref="WriteChunk"/> 的字节布局完全一致。
    /// </summary>
    private static int WriteIdatHeaderAndCrc(Span<byte> destination, int position, int dataLength)
    {
        destination[position] = (byte)(dataLength >> 24);
        destination[position + 1] = (byte)(dataLength >> 16);
        destination[position + 2] = (byte)(dataLength >> 8);
        destination[position + 3] = (byte)dataLength;
        destination[position + 4] = 0x49; // 'I'
        destination[position + 5] = 0x44; // 'D'
        destination[position + 6] = 0x41; // 'A'
        destination[position + 7] = 0x54; // 'T'

        var crc = Crc32.Compute(destination.Slice(position + 4, 4 + dataLength));
        destination[position + 8 + dataLength] = (byte)(crc >> 24);
        destination[position + 9 + dataLength] = (byte)(crc >> 16);
        destination[position + 10 + dataLength] = (byte)(crc >> 8);
        destination[position + 11 + dataLength] = (byte)crc;
        return position + 12 + dataLength;
    }

    private static int WriteChunk(Span<byte> destination, int position, uint type, ReadOnlySpan<byte> payload)
    {
        destination[position] = (byte)(payload.Length >> 24);
        destination[position + 1] = (byte)(payload.Length >> 16);
        destination[position + 2] = (byte)(payload.Length >> 8);
        destination[position + 3] = (byte)payload.Length;
        destination[position + 4] = (byte)(type >> 24);
        destination[position + 5] = (byte)(type >> 16);
        destination[position + 6] = (byte)(type >> 8);
        destination[position + 7] = (byte)type;
        payload.CopyTo(destination.Slice(position + 8));

        var crc = Crc32.Compute(destination.Slice(position + 4, 4 + payload.Length));
        destination[position + 8 + payload.Length] = (byte)(crc >> 24);
        destination[position + 9 + payload.Length] = (byte)(crc >> 16);
        destination[position + 10 + payload.Length] = (byte)(crc >> 8);
        destination[position + 11 + payload.Length] = (byte)crc;
        return position + 12 + payload.Length;
    }
}
