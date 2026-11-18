// 六个可脚本构造格式的最小有效样本（D-03）。样本由代码生成，不手写二进制，符合 requirements 5.1-3。
using System.Buffers.Binary;
using System.IO.Compression;

namespace ImgCs.CorpusMutate;

internal static class Seeds
{
    private const int Size = 4;

    /// <summary>格式名 → 种子字节。键用于变异目录分组与清单。</summary>
    public static IReadOnlyList<(string Format, byte[] Data)> BuildAll()
    {
        return
        [
            ("qoi", BuildQoi()),
            ("bmp", BuildBmp()),
            ("pbm", BuildPbm()),
            ("tga", BuildTga()),
            ("png", BuildPng()),
            ("tiff", BuildTiff()),
        ];
    }

    private static byte[] PixelBytes()
    {
        // 4×4 RGB：确定性图案，便于变异后仍能定位结构。
        var pixels = new byte[Size * Size * 3];
        for (var i = 0; i < Size * Size; i++)
        {
            pixels[i * 3] = (byte)(i * 17);
            pixels[i * 3 + 1] = (byte)(255 - i * 11);
            pixels[i * 3 + 2] = (byte)(i * 7 + 3);
        }

        return pixels;
    }

    private static byte[] BuildQoi()
    {
        var data = new List<byte>();
        data.AddRange("qoif"u8.ToArray());
        AddUInt32BigEndian(data, Size);
        AddUInt32BigEndian(data, Size);
        data.Add(4); // 通道数 RGBA
        data.Add(0); // 色彩空间 sRGB

        for (var i = 0; i < Size * Size; i++)
        {
            data.Add(0xFF); // QOI_OP_RGBA
            data.Add((byte)(i * 17));
            data.Add((byte)(255 - i * 11));
            data.Add((byte)(i * 7 + 3));
            data.Add(255);
        }

        data.AddRange([0, 0, 0, 0, 0, 0, 0, 1]); // 结束标记
        return [.. data];
    }

    private static byte[] BuildBmp()
    {
        var pixels = PixelBytes();
        var rowBytes = Size * 3 + (4 - Size * 3 % 4) % 4;
        var pixelBytes = rowBytes * Size;

        var data = new byte[54 + pixelBytes];
        data[0] = (byte)'B';
        data[1] = (byte)'M';
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(2), data.Length);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(10), 54);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(14), 40);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(18), Size);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(22), Size);
        BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(26), 1);
        BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(28), 24);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(34), pixelBytes);

        for (var row = 0; row < Size; row++)
        {
            for (var col = 0; col < Size; col++)
            {
                var src = ((Size - 1 - row) * Size + col) * 3;
                var dst = 54 + row * rowBytes + col * 3;
                data[dst] = pixels[src + 2];
                data[dst + 1] = pixels[src + 1];
                data[dst + 2] = pixels[src];
            }
        }

        return data;
    }

    private static byte[] BuildPbm()
    {
        var header = System.Text.Encoding.ASCII.GetBytes($"P6\n{Size} {Size}\n255\n");
        var pixels = PixelBytes();
        var data = new byte[header.Length + pixels.Length];
        header.CopyTo(data, 0);
        pixels.CopyTo(data, header.Length);
        return data;
    }

    private static byte[] BuildTga()
    {
        var pixels = PixelBytes();
        var data = new byte[18 + pixels.Length];
        data[2] = 2; // 未压缩真彩
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(12), Size);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(14), Size);
        data[16] = 24;
        data[17] = 0x20; // 顶行优先
        for (var i = 0; i < Size * Size; i++)
        {
            data[18 + i * 3] = pixels[i * 3 + 2];
            data[18 + i * 3 + 1] = pixels[i * 3 + 1];
            data[18 + i * 3 + 2] = pixels[i * 3];
        }

        return data;
    }

    private static byte[] BuildPng()
    {
        var raw = new byte[(Size * 4 + 1) * Size];
        var pixels = PixelBytes();
        for (var row = 0; row < Size; row++)
        {
            var rowStart = row * (Size * 4 + 1);
            raw[rowStart] = 0; // 滤波类型 None
            for (var col = 0; col < Size; col++)
            {
                var dst = rowStart + 1 + col * 4;
                var src = (row * Size + col) * 3;
                raw[dst] = pixels[src];
                raw[dst + 1] = pixels[src + 1];
                raw[dst + 2] = pixels[src + 2];
                raw[dst + 3] = 255;
            }
        }

        var idat = Compress(raw);
        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr, Size);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), Size);
        ihdr[8] = 8; // 位深
        ihdr[9] = 6; // RGBA
        ihdr[10] = 0;
        ihdr[11] = 0;
        ihdr[12] = 0;

        var data = new List<byte>();
        data.AddRange([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        AppendChunk(data, "IHDR"u8, ihdr);
        AppendChunk(data, "IDAT"u8, idat);
        AppendChunk(data, "IEND"u8, []);
        return [.. data];
    }

    private static byte[] BuildTiff()
    {
        // 经典小端 TIFF，单条带、未压缩、RGB 8 位。布局：头 8 + IFD 126 + 位深数组 6 + 像素 48。
        const int entryCount = 10;
        const int ifdOffset = 8;
        const int ifdBytes = 2 + entryCount * 12 + 4;
        var bitsOffset = ifdOffset + ifdBytes;
        var pixelOffset = bitsOffset + 6;
        var pixels = PixelBytes();

        var data = new byte[pixelOffset + pixels.Length];
        data[0] = (byte)'I';
        data[1] = (byte)'I';
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(2), 42);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), ifdOffset);

        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(ifdOffset), entryCount);
        var cursor = ifdOffset + 2;
        cursor = WriteEntry(data, cursor, 256, 3, 1, Size); // ImageWidth
        cursor = WriteEntry(data, cursor, 257, 3, 1, Size); // ImageLength
        cursor = WriteEntry(data, cursor, 258, 3, 3, bitsOffset); // BitsPerSample
        cursor = WriteEntry(data, cursor, 259, 3, 1, 1); // Compression = none
        cursor = WriteEntry(data, cursor, 262, 3, 1, 2); // Photometric = RGB
        cursor = WriteEntry(data, cursor, 273, 4, 1, pixelOffset); // StripOffsets
        cursor = WriteEntry(data, cursor, 277, 3, 1, 3); // SamplesPerPixel
        cursor = WriteEntry(data, cursor, 278, 3, 1, Size); // RowsPerStrip
        cursor = WriteEntry(data, cursor, 279, 4, 1, pixels.Length); // StripByteCounts
        _ = WriteEntry(data, cursor, 284, 3, 1, 1); // PlanarConfiguration
        // 下一个 IFD 偏移（0）
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(ifdOffset + 2 + entryCount * 12), 0);

        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(bitsOffset), 8);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(bitsOffset + 2), 8);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(bitsOffset + 4), 8);
        pixels.CopyTo(data, pixelOffset);
        return data;
    }

    private static int WriteEntry(byte[] data, int offset, ushort tag, ushort type, int count, int value)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset), tag);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset + 2), type);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(offset + 4), count);
        if (type == 3 && count == 1)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset + 8), (ushort)value);
        }
        else
        {
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(offset + 8), value);
        }

        return offset + 12;
    }

    private static byte[] Compress(byte[] raw)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.NoCompression, leaveOpen: true))
        {
            zlib.Write(raw);
        }

        return output.ToArray();
    }

    private static void AppendChunk(List<byte> data, ReadOnlySpan<byte> type, byte[] payload)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, payload.Length);
        data.AddRange(length.ToArray());
        data.AddRange(type.ToArray());
        data.AddRange(payload);

        var crcInput = new byte[4 + payload.Length];
        type.CopyTo(crcInput);
        payload.CopyTo(crcInput, 4);
        Span<byte> crc = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crc, Crc32(crcInput));
        data.AddRange(crc.ToArray());
    }

    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var value in data)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? 0xEDB88320u ^ (crc >> 1) : crc >> 1;
            }
        }

        return ~crc;
    }

    private static void AddUInt32BigEndian(List<byte> data, int value)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(buffer, value);
        data.AddRange(buffer.ToArray());
    }
}
