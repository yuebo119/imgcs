// TIFF 像素解码：条带/平铺解压、Predictor、位深归一化与 RGBA8 写出。
using System.IO.Compression;
using ImgCs.Core.Memory;

namespace ImgCs.Codecs.Tiff;

internal static class TiffDecoder
{
    public static bool TryDecode(TiffFile file, ReadOnlySpan<byte> data, Span<byte> destination, int stride, out DecodeError error)
    {
        error = DecodeError.None;
        var bytesPerSample = file.BitsPerSample / 8;
        var rowBytesPerTile = 0;

        if (file.TileOffsets.Length > 0)
        {
            var tileColumns = (file.Width + file.TileWidth - 1) / file.TileWidth;
            var tileRows = (file.Height + file.TileLength - 1) / file.TileLength;
            if (file.TileOffsets.Length < tileColumns * tileRows) { error = DecodeError.InvalidData; return false; }
            rowBytesPerTile = file.TileWidth * file.SamplesPerPixel * bytesPerSample;

            for (var index = 0; index < file.TileOffsets.Length; index++)
            {
                var tileX = index % tileColumns;
                var tileY = index / tileColumns;
                if (tileY >= tileRows) break;

                var buffer = new byte[rowBytesPerTile * file.TileLength];
                if (!Decompress(file, data, file.TileOffsets[index], file.TileByteCounts[index], buffer, rowBytesPerTile, file.TileLength, out error)) return false;
                ApplyPredictor(file, buffer, file.TileWidth, file.TileLength, out error);
                if (error != DecodeError.None) return false;

                WriteBlock(file, buffer, file.TileWidth, file.TileLength, tileX * file.TileWidth, tileY * file.TileLength, destination, stride);
            }

            return true;
        }

        var strips = file.StripOffsets.Length;
        var rowsPerStrip = file.RowsPerStrip;
        var stripRowBytes = file.Width * file.SamplesPerPixel * bytesPerSample;
        var stripBuffer = new byte[stripRowBytes * Math.Min(rowsPerStrip, file.Height)];

        for (var strip = 0; strip < strips; strip++)
        {
            var startRow = strip * rowsPerStrip;
            if (startRow >= file.Height) break;
            var rows = Math.Min(rowsPerStrip, file.Height - startRow);
            var expected = stripRowBytes * rows;

            // 无压缩且无 Predictor：源数据可直接写出，省一次整条带拷贝
            if (file.Compression == 1 && file.Predictor != 2)
            {
                var offset = file.StripOffsets[strip];
                if (offset + expected > data.Length) { error = DecodeError.Truncated; return false; }
                WriteBlock(file, data.Slice(offset, expected), file.Width, rows, 0, startRow, destination, stride);
                continue;
            }

            if (!Decompress(file, data, file.StripOffsets[strip], file.StripByteCounts[strip], stripBuffer, stripRowBytes, rows, out error)) return false;
            ApplyPredictor(file, stripBuffer, file.Width, rows, out error);
            if (error != DecodeError.None) return false;

            WriteBlock(file, stripBuffer.AsSpan(0, expected), file.Width, rows, 0, startRow, destination, stride);
        }

        return true;
    }

    private static bool Decompress(TiffFile file, ReadOnlySpan<byte> data, int offset, int byteCount, byte[] destination, int rowBytes, int rows, out DecodeError error)
    {
        error = DecodeError.None;
        var expected = rowBytes * rows;
        if (offset + byteCount > data.Length) { error = DecodeError.Truncated; return false; }
        var raw = data.Slice(offset, byteCount);

        switch (file.Compression)
        {
            case 1:
                if (byteCount < expected) { error = DecodeError.Truncated; return false; }
                raw[..expected].CopyTo(destination);
                return true;

            case 5:
            {
                var produced = LzwDecoder.Decode(raw, destination);
                if (produced < expected) { error = DecodeError.Truncated; return false; }
                return true;
            }

            case 8:
            case 32946:
            {
                try
                {
                    using var input = new MemoryStream(raw.ToArray(), writable: false);
                    using var zlib = new ZLibStream(input, CompressionMode.Decompress);
                    var total = 0;
                    while (total < expected)
                    {
                        var read = zlib.Read(destination, total, expected - total);
                        if (read == 0) break;
                        total += read;
                    }

                    if (total < expected) { error = DecodeError.Truncated; return false; }
                    return true;
                }
                catch (InvalidDataException)
                {
                    error = DecodeError.InvalidData;
                    return false;
                }
            }

            case 32773:
            {
                var produced = PackBitsDecoder.Decode(raw, destination);
                if (produced < expected) { error = DecodeError.Truncated; return false; }
                return true;
            }

            default:
                error = DecodeError.UnsupportedFeature;
                return false;
        }
    }

    private static void ApplyPredictor(TiffFile file, byte[] buffer, int width, int rows, out DecodeError error)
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

    private static void WriteBlock(TiffFile file, ReadOnlySpan<byte> buffer, int blockWidth, int blockHeight, int blockX, int blockY, Span<byte> destination, int stride)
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

                    var sourceOffset = 0;
                    var targetOffset = 0;
                    for (var x = 0; x < copyWidth; x++)
                    {
                        target[targetOffset] = source[sourceOffset];
                        target[targetOffset + 1] = source[sourceOffset + 1];
                        target[targetOffset + 2] = source[sourceOffset + 2];
                        target[targetOffset + 3] = 255;
                        sourceOffset += 3;
                        targetOffset += 4;
                    }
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
                        var colorMap = file.ColorMap!;
                        var entries = colorMap.Length / 3;
                        if (index >= entries)
                        {
                            destinationRow[offset] = 0;
                            destinationRow[offset + 1] = 0;
                            destinationRow[offset + 2] = 0;
                            destinationRow[offset + 3] = 255;
                            break;
                        }

                        destinationRow[offset] = (byte)(colorMap[index] / 257);
                        destinationRow[offset + 1] = (byte)(colorMap[entries + index] / 257);
                        destinationRow[offset + 2] = (byte)(colorMap[2 * entries + index] / 257);
                        destinationRow[offset + 3] = 255;
                        break;
                    }
                }
            }
        }
    }

    private static byte ReadSample(TiffFile file, ReadOnlySpan<byte> buffer, int offset)
    {
        if (file.BitsPerSample == 8) return buffer[offset];
        var value = file.LittleEndian
            ? buffer[offset] | buffer[offset + 1] << 8
            : buffer[offset] << 8 | buffer[offset + 1];
        return (byte)((value * 255 + 32767) / 65535);
    }

    private static byte Unpremultiply(byte color, byte alpha) =>
        (byte)Math.Min(255, color * 255 / alpha);
}

/// <summary>TIFF LZW 解码：MSB 优先打包，早切换（early change）。</summary>
internal static class LzwDecoder
{
    public static int Decode(ReadOnlySpan<byte> data, byte[] output)
    {
        const int clearCode = 256;
        const int endCode = 257;
        var prefix = new short[4096];
        var suffix = new byte[4096];
        var first = new byte[4096];
        var stack = new byte[4096];
        for (var i = 0; i < 256; i++)
        {
            prefix[i] = -1;
            suffix[i] = (byte)i;
            first[i] = (byte)i;
        }

        var nextCode = endCode + 1;
        var codeSize = 9;
        var bitBuffer = 0;
        var bitCount = 0;
        var position = 0;
        var previous = -1;
        var written = 0;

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
                if (code >= 256 || written >= output.Length) return written;
                output[written++] = (byte)code;
                previous = code;
                continue;
            }

            int current;
            if (code < nextCode) current = code;
            else if (code == nextCode) current = -1;
            else return written;

            var stackSize = 0;
            var walk = current == -1 ? previous : code;
            while (walk >= 0 && stackSize < stack.Length)
            {
                stack[stackSize++] = suffix[walk];
                walk = prefix[walk];
            }

            if (stackSize == 0) return written;
            var firstChar = stack[stackSize - 1];
            for (var i = stackSize - 1; i >= 0; i--)
            {
                if (written >= output.Length) return written;
                output[written++] = stack[i];
            }

            if (current == -1)
            {
                if (written >= output.Length) return written;
                output[written++] = firstChar;
            }

            if (nextCode < 4096)
            {
                prefix[nextCode] = (short)previous;
                suffix[nextCode] = firstChar;
                first[nextCode] = first[previous];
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
        var position = 0;
        var written = 0;
        while (position < data.Length && written < output.Length)
        {
            var header = (sbyte)data[position++];
            if (header >= 0)
            {
                var count = header + 1;
                for (var i = 0; i < count && position < data.Length && written < output.Length; i++)
                {
                    output[written++] = data[position++];
                }

                continue;
            }

            if (header == -128) continue; // 无操作
            var run = 1 - header;
            if (position >= data.Length) break;
            var value = data[position++];
            for (var i = 0; i < run && written < output.Length; i++) output[written++] = value;
        }

        return written;
    }
}
