// TIFF 像素解码：条带/平铺解压、Predictor、位深归一化与 RGBA8 写出。
using ImgCs.Primitives.Memory;
using ImgCs.Core.Pixels;

namespace ImgCs.Codecs.Tiff;

internal static class TiffDecoder
{
    /// <summary>分段归因开关：只在诊断入口打开，生产路径保持 false（零计时开销）。</summary>
    internal static bool PhaseTrace;

    /// <summary>条带解码分段（诊断）：解压（含 LZW/Deflate）/ 反预测 / 行写出 / 总耗时。</summary>
    internal static (double DecompressMs, double PredictorMs, double WriteMs, double TotalMs) DecodePhaseMs;

    private static readonly double _msPerTick = 1000.0 / System.Diagnostics.Stopwatch.Frequency;

    public static bool TryDecode(TiffPlan file, ReadOnlySpan<byte> data, Span<byte> destination, int stride, out DecodeError error)
    {
        error = DecodeError.None;
        var bytesPerSample = file.BitsPerSample / 8;

        if (file.TileOffsets.Length > 0)
        {
            var tileColumns = ((long)file.Width + file.TileWidth - 1) / file.TileWidth;
            var tileRows = ((long)file.Height + file.TileLength - 1) / file.TileLength;
            if (tileColumns > int.MaxValue || tileRows > int.MaxValue || tileColumns * tileRows > file.TileOffsets.Length)
            {
                error = DecodeError.InvalidData;
                return false;
            }

            var rowBytesPerTileLong = (long)file.TileWidth * file.SamplesPerPixel * bytesPerSample;
            var tileBufferLength = rowBytesPerTileLong * file.TileLength;
            if (rowBytesPerTileLong > int.MaxValue || tileBufferLength > int.MaxValue)
            {
                error = DecodeError.DimensionTooLarge;
                return false;
            }

            var rowBytesPerTile = (int)rowBytesPerTileLong;
            var tileColumnsInt = (int)tileColumns;
            var tileRowsInt = (int)tileRows;

            // 平铺缓冲在循环外租一次、循环内复用：旧实现在每个 tile 里 new，tile 越多分配越多
            // （ADR-003 检查方式第 1 条要求单次解码分配 < 1 KB）。
            var tileBuffer = BufferPool.Rent((int)tileBufferLength);
            try
            {
                for (var index = 0; index < file.TileOffsets.Length; index++)
                {
                    var tileX = index % tileColumnsInt;
                    var tileY = index / tileColumnsInt;
                    if (tileY >= tileRowsInt) break;

                    var buffer = tileBuffer;
                    if (!Decompress(file, data, file.TileOffsets[index], file.TileByteCounts[index], buffer, rowBytesPerTile, file.TileLength, out error)) return false;
                    ApplyPredictor(file, buffer, file.TileWidth, file.TileLength, out error);
                    if (error != DecodeError.None) return false;

                    WriteBlock(file, buffer, file.TileWidth, file.TileLength, tileX * file.TileWidth, tileY * file.TileLength, destination, stride);
                }
            }
            finally
            {
                BufferPool.Return(tileBuffer);
            }

            return true;
        }

        var trace = PhaseTrace;
        var traceStart = trace ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        var decompressMs = 0.0;
        var predictorMs = 0.0;
        var writeMs = 0.0;
        var strips = file.StripOffsets.Length;
        if (strips == 0)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        var rowsPerStrip = file.RowsPerStrip;
        if (rowsPerStrip <= 0)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        var stripRowBytesLong = (long)file.Width * file.SamplesPerPixel * bytesPerSample;
        var stripBufferLength = stripRowBytesLong * Math.Min(rowsPerStrip, file.Height);
        if (stripRowBytesLong > int.MaxValue || stripBufferLength > int.MaxValue)
        {
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        var stripRowBytes = (int)stripRowBytesLong;
        // 条带缓冲池化：一次解码租一次、整条带循环复用（ADR-003 检查方式第 1 条 < 1 KB/次）。
        var stripBuffer = BufferPool.Rent((int)stripBufferLength);
        try
        {
            for (var strip = 0; strip < strips; strip++)
            {
                var startRowLong = (long)strip * rowsPerStrip;
                if (startRowLong >= file.Height) break;
                var startRow = (int)startRowLong;
                var rows = Math.Min(rowsPerStrip, file.Height - startRow);
                var expectedLong = stripRowBytesLong * rows;
                if (expectedLong > int.MaxValue)
                {
                    error = DecodeError.DimensionTooLarge;
                    return false;
                }

                var expected = (int)expectedLong;

                // 无压缩且无 Predictor：源数据可直接写出，省一次整条带拷贝
                if (file.Compression == 1 && file.Predictor != 2)
                {
                    var offset = file.StripOffsets[strip];
                    if (offset < 0 || (long)offset + expected > data.Length) { error = DecodeError.Truncated; return false; }
                    WriteBlock(file, data.Slice(offset, expected), file.Width, rows, 0, startRow, destination, stride);
                    continue;
                }

                var decompressStart = trace ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                if (!Decompress(file, data, file.StripOffsets[strip], file.StripByteCounts[strip], stripBuffer, stripRowBytes, rows, out error)) return false;
                if (trace) decompressMs += (System.Diagnostics.Stopwatch.GetTimestamp() - decompressStart) * _msPerTick;
                var predictorStart = trace ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                ApplyPredictor(file, stripBuffer, file.Width, rows, out error);
                if (error != DecodeError.None) return false;
                if (trace) predictorMs += (System.Diagnostics.Stopwatch.GetTimestamp() - predictorStart) * _msPerTick;
                var writeStart = trace ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                WriteBlock(file, stripBuffer.AsSpan(0, expected), file.Width, rows, 0, startRow, destination, stride);
                if (trace) writeMs += (System.Diagnostics.Stopwatch.GetTimestamp() - writeStart) * _msPerTick;
            }
        }
        finally
        {
            BufferPool.Return(stripBuffer);
        }

        if (trace)
        {
            DecodePhaseMs = (decompressMs, predictorMs, writeMs, (System.Diagnostics.Stopwatch.GetTimestamp() - traceStart) * _msPerTick);
        }

        return true;
    }

    /// <summary>浮点 TIFF 解码（SampleFormat=3、32 位），输出 RGBA float；alpha 缺省 1.0（ADR-016）。</summary>
    public static bool TryDecodeFloat(TiffPlan file, ReadOnlySpan<byte> data, Span<float> destination, int strideFloats, out DecodeError error)
    {
        error = DecodeError.None;
        if (!file.IsFloat)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        const int bytesPerSample = 4;

        if (file.TileOffsets.Length > 0)
        {
            var tileColumns = ((long)file.Width + file.TileWidth - 1) / file.TileWidth;
            var tileRows = ((long)file.Height + file.TileLength - 1) / file.TileLength;
            if (tileColumns > int.MaxValue || tileRows > int.MaxValue || tileColumns * tileRows > file.TileOffsets.Length)
            {
                error = DecodeError.InvalidData;
                return false;
            }

            var rowBytesPerTileLong = (long)file.TileWidth * file.SamplesPerPixel * bytesPerSample;
            var tileBufferLength = rowBytesPerTileLong * file.TileLength;
            if (rowBytesPerTileLong > int.MaxValue || tileBufferLength > int.MaxValue)
            {
                error = DecodeError.DimensionTooLarge;
                return false;
            }

            var rowBytesPerTile = (int)rowBytesPerTileLong;
            var tileColumnsInt = (int)tileColumns;
            var tileRowsInt = (int)tileRows;
            var tileBuffer = BufferPool.Rent((int)tileBufferLength);
            try
            {
                for (var index = 0; index < file.TileOffsets.Length; index++)
                {
                    var tileX = index % tileColumnsInt;
                    var tileY = index / tileColumnsInt;
                    if (tileY >= tileRowsInt) break;

                    if (!Decompress(file, data, file.TileOffsets[index], file.TileByteCounts[index], tileBuffer, rowBytesPerTile, file.TileLength, out error)) return false;
                    WriteBlockFloat(file, tileBuffer, file.TileWidth, file.TileLength, tileX * file.TileWidth, tileY * file.TileLength, destination, strideFloats);
                }
            }
            finally
            {
                BufferPool.Return(tileBuffer);
            }

            return true;
        }

        var strips = file.StripOffsets.Length;
        if (strips == 0)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        var rowsPerStrip = file.RowsPerStrip;
        if (rowsPerStrip <= 0)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        var stripRowBytesLong = (long)file.Width * file.SamplesPerPixel * bytesPerSample;
        var stripBufferLength = stripRowBytesLong * Math.Min(rowsPerStrip, file.Height);
        if (stripRowBytesLong > int.MaxValue || stripBufferLength > int.MaxValue)
        {
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        var stripRowBytes = (int)stripRowBytesLong;
        var stripBuffer = BufferPool.Rent((int)stripBufferLength);
        try
        {
            for (var strip = 0; strip < strips; strip++)
            {
                var startRowLong = (long)strip * rowsPerStrip;
                if (startRowLong >= file.Height) break;
                var startRow = (int)startRowLong;
                var rows = Math.Min(rowsPerStrip, file.Height - startRow);
                var expectedLong = stripRowBytesLong * rows;
                if (expectedLong > int.MaxValue)
                {
                    error = DecodeError.DimensionTooLarge;
                    return false;
                }

                var expected = (int)expectedLong;
                if (file.Compression == 1 && file.Predictor != 2)
                {
                    var offset = file.StripOffsets[strip];
                    if (offset < 0 || (long)offset + expected > data.Length) { error = DecodeError.Truncated; return false; }
                    WriteBlockFloat(file, data.Slice(offset, expected), file.Width, rows, 0, startRow, destination, strideFloats);
                    continue;
                }

                if (!Decompress(file, data, file.StripOffsets[strip], file.StripByteCounts[strip], stripBuffer, stripRowBytes, rows, out error)) return false;
                WriteBlockFloat(file, stripBuffer.AsSpan(0, expected), file.Width, rows, 0, startRow, destination, strideFloats);
            }
        }
        finally
        {
            BufferPool.Return(stripBuffer);
        }

        return true;
    }

    private static void WriteBlockFloat(TiffPlan file, ReadOnlySpan<byte> buffer, int blockWidth, int blockHeight, int blockX, int blockY, Span<float> destination, int strideFloats)
    {
        var samples = file.SamplesPerPixel;
        var pixelStride = samples * 4;
        var maxX = Math.Min(blockWidth, file.Width - blockX);
        if (maxX <= 0) return;

        for (var y = 0; y < blockHeight; y++)
        {
            var targetY = blockY + y;
            if (targetY >= file.Height) break;
            var rowOffset = y * blockWidth * pixelStride;
            var targetRow = targetY * strideFloats;
            for (var x = 0; x < maxX; x++)
            {
                var o = rowOffset + x * pixelStride;
                float r, g, b, a;
                if (file.Photometric == 2)
                {
                    r = ReadFloat(buffer, o, file.LittleEndian);
                    g = ReadFloat(buffer, o + 4, file.LittleEndian);
                    b = ReadFloat(buffer, o + 8, file.LittleEndian);
                    a = samples >= 4 ? ReadFloat(buffer, o + 12, file.LittleEndian) : 1f;
                }
                else
                {
                    r = ReadFloat(buffer, o, file.LittleEndian);
                    g = r;
                    b = r;
                    a = samples >= 2 ? ReadFloat(buffer, o + 4, file.LittleEndian) : 1f;
                }

                var p = targetRow + (blockX + x) * 4;
                destination[p] = r;
                destination[p + 1] = g;
                destination[p + 2] = b;
                destination[p + 3] = a;
            }
        }
    }

    private static float ReadFloat(ReadOnlySpan<byte> buffer, int offset, bool littleEndian)
    {
        var bits = littleEndian
            ? System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(buffer.Slice(offset, 4))
            : System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(buffer.Slice(offset, 4));
        return BitConverter.Int32BitsToSingle(bits);
    }

    private static bool Decompress(TiffPlan file, ReadOnlySpan<byte> data, int offset, int byteCount, byte[] destination, int rowBytes, int rows, out DecodeError error)
    {
        error = DecodeError.None;
        var expected = (long)rowBytes * rows;
        if (offset < 0 || byteCount < 0 || (long)offset + byteCount > data.Length) { error = DecodeError.Truncated; return false; }
        if (expected > destination.Length) { error = DecodeError.DestinationTooSmall; return false; }
        var expectedInt = (int)expected;
        var raw = data.Slice(offset, byteCount);

        switch (file.Compression)
        {
            case 1:
                if (byteCount < expectedInt) { error = DecodeError.Truncated; return false; }
                raw[..expectedInt].CopyTo(destination);
                return true;

            case 5:
            {
                var produced = LzwDecoder.Decode(raw, destination);
                if (produced < expectedInt) { error = DecodeError.Truncated; return false; }
                return true;
            }

            case 8:
            case 32946:
            {
                return TryInflateZeroCopy(raw, destination, expectedInt, ref error);
            }

            case 32773:
            {
                var produced = PackBitsDecoder.Decode(raw, destination);
                if (produced < expectedInt) { error = DecodeError.Truncated; return false; }
                return true;
            }

            default:
                error = DecodeError.UnsupportedFeature;
                return false;
        }
    }

    private static void ApplyPredictor(TiffPlan file, byte[] buffer, int width, int rows, out DecodeError error)
    {
        error = DecodeError.None;
        if (file.Predictor != 2) return;

        var samples = file.SamplesPerPixel;
        var bytesPerSample = file.BitsPerSample / 8;
        var stride = samples * bytesPerSample;
        var rowBytes = width * stride;

        for (var row = 0; row < rows; row++)
        {
            var offset = row * rowBytes;
            if (bytesPerSample == 1)
            {
                for (var i = stride; i < rowBytes; i++) buffer[offset + i] = (byte)(buffer[offset + i] + buffer[offset + i - stride]);
            }
            else
            {
                for (var i = stride; i < rowBytes; i += 2)
                {
                    var previousIndex = offset + i - stride;
                    var previous = file.LittleEndian
                        ? buffer[previousIndex] | buffer[previousIndex + 1] << 8
                        : buffer[previousIndex] << 8 | buffer[previousIndex + 1];
                    var currentIndex = offset + i;
                    var current = file.LittleEndian
                        ? buffer[currentIndex] | buffer[currentIndex + 1] << 8
                        : buffer[currentIndex] << 8 | buffer[currentIndex + 1];
                    var value = (current + previous) & 0xFFFF;
                    buffer[currentIndex] = (byte)(file.LittleEndian ? value & 0xFF : value >> 8);
                    buffer[currentIndex + 1] = (byte)(file.LittleEndian ? value >> 8 : value & 0xFF);
                }
            }
        }
    }

    private static void WriteBlock(TiffPlan file, ReadOnlySpan<byte> buffer, int blockWidth, int blockHeight, int blockX, int blockY, Span<byte> destination, int stride)
    {
        var samples = file.SamplesPerPixel;
        var bytesPerSample = file.BitsPerSample / 8;
        var pixelStride = samples * bytesPerSample;
        var rowBytes = blockWidth * pixelStride;

        // 常见形态走紧凑循环：8 位 RGB/RGBA 与 8 位灰度（不做逐像素分派与重复边界检查）
        if (bytesPerSample == 1 && !file.AlphaAssociated)
        {
            var copyWidth = Math.Min(blockWidth, Math.Max(0, file.Width - blockX));
            if (file.Photometric == 2 && samples is 3 or 4)
            {
                for (var row = 0; row < blockHeight; row++)
                {
                    var y = blockY + row;
                    if (y >= file.Height) break;
                    var source = buffer.Slice(row * rowBytes, copyWidth * pixelStride);
                    var target = destination.Slice(y * stride + blockX * 4, copyWidth * 4);
                    if (samples == 4)
                    {
                        // RGBA 8 位：源与目标同为每像素 4 字节，整行直接拷贝
                        source.CopyTo(target);
                        continue;
                    }

                    PixelOps.Rgb24ToRgba(source, copyWidth * 3, target, copyWidth * 4, copyWidth, 1, swapRedBlue: false);
                }

                return;
            }

            if (file.Photometric is 0 or 1 && samples is 1 or 2)
            {
                for (var row = 0; row < blockHeight; row++)
                {
                    var y = blockY + row;
                    if (y >= file.Height) break;
                    var source = buffer.Slice(row * rowBytes, copyWidth * pixelStride);
                    var target = destination.Slice(y * stride + blockX * 4, copyWidth * 4);
                    var sourceOffset = 0;
                    var targetOffset = 0;
                    var invert = file.Photometric == 0;
                    for (var x = 0; x < copyWidth; x++)
                    {
                        var gray = source[sourceOffset];
                        if (invert) gray = (byte)(255 - gray);
                        target[targetOffset] = gray;
                        target[targetOffset + 1] = gray;
                        target[targetOffset + 2] = gray;
                        target[targetOffset + 3] = samples == 2 ? source[sourceOffset + 1] : (byte)255;
                        sourceOffset += pixelStride;
                        targetOffset += 4;
                    }
                }

                return;
            }
        }

        for (var row = 0; row < blockHeight; row++)
        {
            var y = blockY + row;
            if (y >= file.Height) break;
            var destinationRow = destination.Slice(y * stride, file.Width * 4);

            for (var x = 0; x < blockWidth; x++)
            {
                var targetX = blockX + x;
                if (targetX >= file.Width) break;
                var offset = targetX * 4;
                var sampleOffset = row * rowBytes + x * pixelStride;

                switch (file.Photometric)
                {
                    case 0:
                    case 1:
                    {
                        var gray = ReadSample(file, buffer, sampleOffset);
                        if (file.Photometric == 0) gray = (byte)(255 - gray);
                        var alpha = (byte)255;
                        if (samples >= 2) alpha = ReadSample(file, buffer, sampleOffset + bytesPerSample);
                        destinationRow[offset] = gray;
                        destinationRow[offset + 1] = gray;
                        destinationRow[offset + 2] = gray;
                        destinationRow[offset + 3] = alpha;
                        break;
                    }

                    case 2:
                    {
                        var r = ReadSample(file, buffer, sampleOffset);
                        var g = ReadSample(file, buffer, sampleOffset + bytesPerSample);
                        var b = ReadSample(file, buffer, sampleOffset + bytesPerSample * 2);
                        var alpha = (byte)255;
                        if (samples >= 4)
                        {
                            alpha = ReadSample(file, buffer, sampleOffset + bytesPerSample * 3);
                            if (file.AlphaAssociated && alpha != 0 && alpha != 255)
                            {
                                r = Unpremultiply(r, alpha);
                                g = Unpremultiply(g, alpha);
                                b = Unpremultiply(b, alpha);
                            }
                        }

                        destinationRow[offset] = r;
                        destinationRow[offset + 1] = g;
                        destinationRow[offset + 2] = b;
                        destinationRow[offset + 3] = alpha;
                        break;
                    }

                    case 3:
                    {
                        var index = ReadSample(file, buffer, sampleOffset);
                        var colorMap = file.ColorMap;
                        var entries = colorMap.Length / 3;
                        if (index >= entries)
                        {
                            destinationRow[offset] = 0;
                            destinationRow[offset + 1] = 0;
                            destinationRow[offset + 2] = 0;
                            destinationRow[offset + 3] = 255;
                            break;
                        }

                        destinationRow[offset] = (byte)((ushort)colorMap[index] / 257);
                        destinationRow[offset + 1] = (byte)((ushort)colorMap[entries + index] / 257);
                        destinationRow[offset + 2] = (byte)((ushort)colorMap[2 * entries + index] / 257);
                        destinationRow[offset + 3] = 255;
                        break;
                    }
                }
            }
        }
    }

    private static byte ReadSample(TiffPlan file, ReadOnlySpan<byte> buffer, int offset)
    {
        if (file.BitsPerSample == 8) return buffer[offset];
        var value = file.LittleEndian
            ? buffer[offset] | buffer[offset + 1] << 8
            : buffer[offset] << 8 | buffer[offset + 1];
        return (byte)((value * 255 + 32767) / 65535);
    }

    private static byte Unpremultiply(byte color, byte alpha) =>
        (byte)Math.Min(255, color * 255 / alpha);

    /// <summary>
    /// 条带 Deflate 零拷贝：用 <see cref="System.IO.Compression.ZLibDecoder"/> 的跨度入口直接消费源缓冲切片，
    /// 省掉每条带一次「拷进池缓冲 + 包 MemoryStream」。输出满或流结束时停止；
    /// 数据损坏映射为 InvalidData，提前结束按 produced &lt; expected 判 Truncated，与原路径同一判据。
    /// </summary>
    private static bool TryInflateZeroCopy(ReadOnlySpan<byte> raw, Span<byte> destination, int expected, ref DecodeError error)
    {
        if (destination.Length < expected)
        {
            error = DecodeError.DestinationTooSmall;
            return false;
        }

        using var decoder = new System.IO.Compression.ZLibDecoder();
        var output = destination[..expected];
        var input = raw;
        var total = 0;
        while (!input.IsEmpty)
        {
            var status = decoder.Decompress(input, output, out var consumed, out var written);
            input = input[consumed..];
            output = output[written..];
            total += written;

            if (status == System.Buffers.OperationStatus.Done) break;
            if (status == System.Buffers.OperationStatus.InvalidData)
            {
                error = DecodeError.InvalidData;
                return false;
            }

            if (status == System.Buffers.OperationStatus.DestinationTooSmall) break;
        }

        if (total < expected)
        {
            error = DecodeError.Truncated;
            return false;
        }

        return true;
    }
}

/// <summary>TIFF LZW 解码：MSB 优先打包，早切换（early change）。</summary>
internal static class LzwDecoder
{
    public static int Decode(ReadOnlySpan<byte> data, byte[] output)
    {
        const int clearCode = 256;
        const int endCode = 257;
        // 四张表按 4096 项固定大小：栈上分配（16 KB + 8 KB，远低于默认栈预算），
        // 避免每次解码四条新分配（ADR-003 检查方式第 1 条 < 1 KB/次）。
        // BL-100：lengths 表记录每码串长，支撑 walk 链直达写（省 stack 中转）。
        Span<short> prefix = stackalloc short[4096];
        Span<byte> suffix = stackalloc byte[4096];
        Span<byte> first = stackalloc byte[4096];
        Span<byte> stack = stackalloc byte[4096];
        Span<short> lengths = stackalloc short[4096];
        for (var i = 0; i < 256; i++)
        {
            prefix[i] = -1;
            suffix[i] = (byte)i;
            first[i] = (byte)i;
            lengths[i] = 1;
        }

        var nextCode = endCode + 1;
        var codeSize = 9;
        var bitBuffer = 0;
        var bitCount = 0;
        var position = 0;
        var previous = -1;
        var written = 0;

        // 逐字节写输出时 Span 索引的边界检查是本段主要指令开销（解压后 8.29 MB）：
        // 改 ref 直读写，并把「剩余空间够一次复制」的判断提到每段一次。
        ref var outRef = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(output.AsSpan());
        ref var stackRef = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(stack);
        ref var suffixRef = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(suffix);
        ref var prefixRef = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(prefix);
        ref var firstRef = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(first);
        ref var lengthRef = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(lengths);
        var outLength = output.Length;

        while (true)
        {
            while (bitCount < codeSize)
            {
                if (position >= data.Length) return written;
                bitBuffer = bitBuffer << 8 | data[position++];
                bitCount += 8;
            }

            var code = bitBuffer >> (bitCount - codeSize) & ((1 << codeSize) - 1);
            bitCount -= codeSize;

            if (code == clearCode)
            {
                nextCode = endCode + 1;
                codeSize = 9;
                previous = -1;
                continue;
            }

            if (code == endCode) break;

            if (previous == -1)
            {
                if (code >= 256 || written >= outLength) return written;
                System.Runtime.CompilerServices.Unsafe.Add(ref outRef, written++) = (byte)code;
                previous = code;
                continue;
            }

            int current;
            if (code < nextCode) current = code;
            else if (code == nextCode) current = -1;
            else return written;

            // BL-100 直达写：判定流（PhotoLike）平均链长 17.46（GIF 同构段判定语料仅 1.43，
            // 故该形态只在 TIFF 侧实施）。原路径每符号 stackSize 次 stack 写 + stackSize 次
            // stack 读 + stackSize 次 output 写；长度表给出链长后从 output 尾部倒写，
            // 省去 stack 中转（三次访存变一次写）。空间不足回退原 stack 路径（保持截断语义）。
            var walkStart = current == -1 ? previous : code;
            var chainLength = System.Runtime.CompilerServices.Unsafe.Add(ref lengthRef, walkStart);
            var firstChar = (byte)0;
            if (written + chainLength <= outLength)
            {
                ref var tail = ref System.Runtime.CompilerServices.Unsafe.Add(ref outRef, written + chainLength - 1);
                var w = walkStart;
                for (var i = 0; i < chainLength; i++)
                {
                    var s = System.Runtime.CompilerServices.Unsafe.Add(ref suffixRef, w);
                    tail = s;
                    firstChar = s;
                    w = System.Runtime.CompilerServices.Unsafe.Add(ref prefixRef, w);
                    tail = ref System.Runtime.CompilerServices.Unsafe.Subtract(ref tail, 1);
                }

                written += chainLength;
            }
            else
            {
                var stackSize = 0;
                var walk = walkStart;
                while (walk >= 0 && stackSize < stack.Length)
                {
                    System.Runtime.CompilerServices.Unsafe.Add(ref stackRef, stackSize++) =
                        System.Runtime.CompilerServices.Unsafe.Add(ref suffixRef, walk);
                    walk = System.Runtime.CompilerServices.Unsafe.Add(ref prefixRef, walk);
                }

                if (stackSize == 0) return written;
                firstChar = stack[stackSize - 1];
                for (var i = stackSize - 1; i >= 0; i--)
                {
                    if (written >= outLength) return written;
                    System.Runtime.CompilerServices.Unsafe.Add(ref outRef, written++) =
                        System.Runtime.CompilerServices.Unsafe.Add(ref stackRef, i);
                }
            }

            if (current == -1)
            {
                if (written >= outLength) return written;
                System.Runtime.CompilerServices.Unsafe.Add(ref outRef, written++) = firstChar;
            }

            if (nextCode < 4096)
            {
                System.Runtime.CompilerServices.Unsafe.Add(ref prefixRef, nextCode) = (short)previous;
                System.Runtime.CompilerServices.Unsafe.Add(ref suffixRef, nextCode) = firstChar;
                System.Runtime.CompilerServices.Unsafe.Add(ref firstRef, nextCode) =
                    System.Runtime.CompilerServices.Unsafe.Add(ref firstRef, previous);
                // 新条目串 = previous 串 + 当前串首字符，长度 = previous 长度 + 1
                System.Runtime.CompilerServices.Unsafe.Add(ref lengthRef, nextCode) =
                    (short)(System.Runtime.CompilerServices.Unsafe.Add(ref lengthRef, previous) + 1);
                nextCode++;
                if (nextCode == (1 << codeSize) - 1 && codeSize < 12) codeSize++;
            }

            previous = code;
        }

        return written;
    }
}

/// <summary>PackBits（TIFF 压缩 32773）。</summary>
internal static class PackBitsDecoder
{
    public static int Decode(ReadOnlySpan<byte> data, byte[] output)
    {
        var target = output.AsSpan();
        var position = 0;
        var written = 0;
        while (position < data.Length && written < target.Length)
        {
            var header = (sbyte)data[position++];
            if (header >= 0)
            {
                // 字面段可整段拷贝（逐字节循环在长字面段上是纯开销）
                var count = Math.Min(Math.Min(header + 1, data.Length - position), target.Length - written);
                if (count <= 0) break;
                data.Slice(position, count).CopyTo(target[written..]);
                position += count;
                written += count;
                continue;
            }

            if (header == -128) continue; // 无操作
            var run = 1 - header;
            if (position >= data.Length) break;
            var value = data[position++];
            var repeat = Math.Min(run, target.Length - written);
            if (repeat > 0) target.Slice(written, repeat).Fill(value);
            written += repeat;
        }

        return written;
    }
}
