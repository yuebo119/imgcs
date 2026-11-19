// PNG 编码（T-M2-07）：逐行自适应滤波（ADR-PNG-FILTER）+ BCL zlib（ADR-006）+ 两段式输出。
using System.Buffers;
using System.IO.Compression;
using ImgCs.Core;
using ImgCs.Core.Memory;

namespace ImgCs.Codecs.Png;

internal static partial class PngCodec
{
    public const int CompressionLevelEquivalent = 6;

    public static int GetMaxEncodedSize(int width, int height)
    {
        // 滤波后原始字节 × 2：DEFLATE 动态 Huffman 对不可压缩数据的 literal 最深 15 bit（≈1.875×膨胀），
        // 旧公式 raw+常数 在白噪声语料下实测产物超界（10.37 MB > 8.29 MB 上界），靠池桶对齐掩盖。
        var raw = (long)height * (width * 4 + 1);
        return (int)Math.Min(int.MaxValue, raw * 2 + 8 + 25 + 12 + 12 + 12 + 1024 + 768);
    }

    public static bool TryEncode(ReadOnlySpan<byte> rgba, int width, int height, int sourceStride, PngEncodeOptions options, Span<byte> destination, out int bytesWritten, out EncodeError error)
    {
        bytesWritten = 0;
        error = EncodeError.None;

        if (width <= 0 || height <= 0 || sourceStride < width * 4)
        {
            error = EncodeError.InvalidArgument;
            return false;
        }

        if (!ImageLimits.IsValid(width, height))
        {
            error = EncodeError.DimensionTooLarge;
            return false;
        }

        var (colorType, palette, transparency) = ChooseColorType(rgba, width, height, sourceStride, options);
        if (colorType < 0)
        {
            error = EncodeError.CannotEncode;
            return false;
        }

        var bound = GetMaxEncodedSize(width, height);
        var buffer = BufferPool.Rent(bound);
        try
        {
            var written = Encode(rgba, width, height, sourceStride, colorType, palette, transparency, buffer);
            bytesWritten = written;

            if (destination.Length < written)
            {
                error = EncodeError.BufferTooSmall;
                return false;
            }

            buffer.AsSpan(0, written).CopyTo(destination);
            return true;
        }
        finally
        {
            BufferPool.Return(buffer);
        }
    }

    private static int Encode(ReadOnlySpan<byte> rgba, int width, int height, int sourceStride, int colorType, byte[]? palette, byte[]? transparency, byte[] destination)
    {
        var channels = colorType switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, 6 => 4, _ => 4 };
        var rowBytes = width * channels;
        var rawBytes = (rowBytes + 1) * height;
        var raw = ArrayPool<byte>.Shared.Rent(rawBytes);
        var previous = new byte[rowBytes];
        var candidate = new byte[rowBytes];
        var best = new byte[rowBytes];
        byte[]? compressed = null;

        try
        {
            var rawOffset = 0;
            for (var y = 0; y < height; y++)
            {
                var row = rgba.Slice(y * sourceStride, width * 4);
                BuildRow(row, colorType, palette, width, candidate);

                var bestFilter = 0;
                long bestScore = long.MaxValue;
                for (var filter = 0; filter <= 4; filter++)
                {
                    var score = ApplyFilter(filter, channels, candidate, previous, best);
                    if (score < bestScore)
                    {
                        bestScore = score;
                        bestFilter = filter;
                    }
                }

                // 重新生成选中滤波器的字节（循环里 best 只保留了最后一个候选）。
                ApplyFilter(bestFilter, channels, candidate, previous, best);

                raw[rawOffset++] = (byte)bestFilter;
                best.CopyTo(raw, rawOffset);
                rawOffset += rowBytes;
                candidate.CopyTo(previous); // 下一行的 Up/Paeth 预测要用未滤波的原始行
            }

            compressed = Compress(raw.AsSpan(0, rawBytes), out var compressedLength);
            var position = 0;
            WriteSignature(destination);
            position = 8;
            position = WriteIhdr(destination, position, width, height, colorType);
            if (palette is not null) position = WritePalette(destination, position, palette);
            if (transparency is not null && colorType == 3) position = WriteChunk(destination, position, 0x74524E53, transparency);
            position = WriteChunk(destination, position, 0x49444154, compressed.AsSpan(0, compressedLength));
            position = WriteChunk(destination, position, 0x49454E44, []);
            return position;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(raw);
            if (compressed is not null) BufferPool.Return(compressed);
        }
    }

    private static void BuildRow(ReadOnlySpan<byte> rgba, int colorType, byte[]? palette, int width, Span<byte> row)
    {
        switch (colorType)
        {
            case 0: // 灰度
                for (var x = 0; x < width; x++) row[x] = rgba[x * 4];
                break;

            case 2: // RGB
                for (var x = 0; x < width; x++)
                {
                    row[x * 3] = rgba[x * 4];
                    row[x * 3 + 1] = rgba[x * 4 + 1];
                    row[x * 3 + 2] = rgba[x * 4 + 2];
                }

                break;

            case 3: // 调色板索引
                for (var x = 0; x < width; x++)
                {
                    var r = rgba[x * 4];
                    var g = rgba[x * 4 + 1];
                    var b = rgba[x * 4 + 2];
                    row[x] = (byte)FindPaletteIndex(palette!, r, g, b);
                }

                break;

            case 4: // 灰度 + Alpha
                for (var x = 0; x < width; x++)
                {
                    row[x * 2] = rgba[x * 4];
                    row[x * 2 + 1] = rgba[x * 4 + 3];
                }

                break;

            default: // RGBA
                for (var x = 0; x < width; x++) rgba.Slice(x * 4, 4).CopyTo(row.Slice(x * 4));
                break;
        }
    }

    private static long ApplyFilter(int filter, int bytesPerPixel, ReadOnlySpan<byte> current, ReadOnlySpan<byte> previous, Span<byte> output)
    {
        long score = 0;
        for (var i = 0; i < current.Length; i++)
        {
            var a = i >= bytesPerPixel ? current[i - bytesPerPixel] : 0;
            var b = previous[i];
            var c = i >= bytesPerPixel ? previous[i - bytesPerPixel] : 0;
            var predictor = filter switch
            {
                0 => 0,
                1 => a,
                2 => b,
                3 => (a + b) >> 1,
                _ => Paeth(a, b, c),
            };

            var value = (byte)(current[i] - predictor);
            output[i] = value;
            score += value < 128 ? value : 256 - value;
        }

        return score;
    }

    private static int Paeth(int a, int b, int c)
    {
        var p = a + b - c;
        var pa = Math.Abs(p - a);
        var pb = Math.Abs(p - b);
        var pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    private static (int ColorType, byte[]? Palette, byte[]? Transparency) ChooseColorType(ReadOnlySpan<byte> rgba, int width, int height, int stride, PngEncodeOptions options)
    {
        if (options.ColorType == PngColorType.Palette)
        {
            var palette = new List<(byte R, byte G, byte B, byte A)>();
            var transparent = false;
            for (var y = 0; y < height; y++)
            {
                var row = rgba.Slice(y * stride, width * 4);
                for (var x = 0; x < width; x++)
                {
                    var pixel = (row[x * 4], row[x * 4 + 1], row[x * 4 + 2], row[x * 4 + 3]);
                    if (!palette.Contains(pixel))
                    {
                        palette.Add(pixel);
                        if (palette.Count > 256) return (-1, null, null);
                    }

                    if (pixel.Item4 != 255) transparent = true;
                }
            }

            var plte = new byte[palette.Count * 3];
            for (var i = 0; i < palette.Count; i++)
            {
                plte[i * 3] = palette[i].R;
                plte[i * 3 + 1] = palette[i].G;
                plte[i * 3 + 2] = palette[i].B;
            }

            var trns = transparent ? new byte[palette.Count] : null;
            if (trns is not null)
            {
                for (var i = 0; i < palette.Count; i++) trns[i] = palette[i].A;
            }

            return (3, plte, trns);
        }

        bool opaque = true;
        bool gray = true;
        for (var y = 0; y < height && (opaque || gray); y++)
        {
            var row = rgba.Slice(y * stride, width * 4);
            for (var x = 0; x < width; x++)
            {
                if (row[x * 4 + 3] != 255) opaque = false;
                if (row[x * 4] != row[x * 4 + 1] || row[x * 4] != row[x * 4 + 2]) gray = false;
                if (!opaque && !gray) break;
            }
        }

        var requested = options.ColorType;
        if (requested == PngColorType.Auto)
        {
            if (opaque && gray) return (0, null, null);
            return (opaque ? 2 : 6, null, null);
        }

        return requested switch
        {
            PngColorType.Grayscale => (0, null, null),
            PngColorType.Rgb => (2, null, null),
            PngColorType.Rgba => (6, null, null),
            PngColorType.GrayAlpha => (4, null, null),
            _ => (-1, null, null),
        };
    }

    private static int FindPaletteIndex(byte[] palette, byte r, byte g, byte b)
    {
        for (var i = 0; i < palette.Length; i += 3)
        {
            if (palette[i] == r && palette[i + 1] == g && palette[i + 2] == b) return i / 3;
        }

        return 0;
    }

    private static byte[] Compress(ReadOnlySpan<byte> raw, out int length)
    {
        var buffer = BufferPool.Rent(raw.Length + 1024);
        using var output = new MemoryStream(buffer, writable: true);
        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(raw);
        }

        length = (int)output.Position;
        return buffer;
    }

    private static void WriteSignature(Span<byte> destination)
    {
        ReadOnlySpan<byte> signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        signature.CopyTo(destination);
    }

    private static int WriteIhdr(Span<byte> destination, int position, int width, int height, int colorType)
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
        payload[8] = 8;           // 位深：编码输出固定 8 位
        payload[9] = (byte)colorType;
        payload[10] = 0;          // 压缩方法
        payload[11] = 0;          // 滤波方法
        payload[12] = 0;          // 无交错
        return WriteChunk(destination, position, 0x49484452, payload);
    }

    private static int WritePalette(Span<byte> destination, int position, byte[] palette) =>
        WriteChunk(destination, position, 0x504C5445, palette);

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
