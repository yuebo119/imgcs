namespace ImgCs.TestKit;

/// <summary>
/// 元数据方向样本的字节构造（IR-01 测试用）：最小 TIFF 结构、PNG 块插入、WebP 块插入。
/// 块级字节可控，不依赖外部工具是否写元数据。
/// </summary>
public static class MetadataSamples
{
    /// <summary>构造最小 TIFF 结构，只含一个 Orientation 条目。</summary>
    public static byte[] BuildExifTiff(int orientation, bool littleEndian = true)
    {
        var buffer = new byte[26]; // 8 头 + 2 条目数 + 12 条目 + 4 next-IFD
        if (littleEndian)
        {
            buffer[0] = (byte)'I';
            buffer[1] = (byte)'I';
            buffer[2] = 0x2A;
            buffer[4] = 0x08; // IFD0 偏移
            buffer[8] = 0x01; // 条目数
            buffer[10] = 0x12; // tag 274
            buffer[11] = 0x01;
            buffer[12] = 0x03; // SHORT
            buffer[14] = 0x01; // count 1
            buffer[18] = (byte)orientation;
        }
        else
        {
            buffer[0] = (byte)'M';
            buffer[1] = (byte)'M';
            buffer[3] = 0x2A;
            buffer[7] = 0x08; // IFD0 偏移
            buffer[9] = 0x01; // 条目数
            buffer[10] = 0x01;
            buffer[11] = 0x12; // tag 274
            buffer[12] = 0x00;
            buffer[13] = 0x03; // SHORT
            buffer[17] = 0x01; // count 1
            buffer[19] = (byte)orientation;
        }

        return buffer;
    }

    /// <summary>把块插入 PNG 的 IEND 之前。</summary>
    public static byte[] InsertPngChunk(byte[] png, string type, byte[] payload)
    {
        var iend = FindIend(png);
        var chunk = BuildChunk(type, payload);
        var result = new byte[png.Length + chunk.Length];
        png.AsSpan(0, iend).CopyTo(result);
        chunk.CopyTo(result.AsSpan(iend));
        png.AsSpan(iend).CopyTo(result.AsSpan(iend + chunk.Length));
        return result;
    }

    /// <summary>把 APP1 段插入 JPEG：SOI 之后、其它段之前。标识如 "Exif\0\0" 或 XMP 标识。</summary>
    public static byte[] InsertJpegApp1(byte[] jpeg, ReadOnlySpan<byte> identifier, byte[] payload)
    {
        var segmentLength = identifier.Length + payload.Length + 2;
        var segment = new byte[4 + identifier.Length + payload.Length];
        segment[0] = 0xFF;
        segment[1] = 0xE1;
        segment[2] = (byte)(segmentLength >> 8);
        segment[3] = (byte)segmentLength;
        identifier.CopyTo(segment.AsSpan(4));
        payload.CopyTo(segment.AsSpan(4 + identifier.Length));

        var result = new byte[jpeg.Length + segment.Length];
        jpeg.AsSpan(0, 2).CopyTo(result);
        segment.CopyTo(result.AsSpan(2));
        jpeg.AsSpan(2).CopyTo(result.AsSpan(2 + segment.Length));
        return result;
    }

    /// <summary>把 EXIF 块插入 WebP：在 RIFF 头之后插入，并更新 RIFF 总长。</summary>
    public static byte[] InsertWebpExif(byte[] webp, int orientation)
    {
        var tiff = BuildExifTiff(orientation);
        var payload = new byte[6 + tiff.Length];
        "Exif\0\0"u8.CopyTo(payload);
        tiff.CopyTo(payload.AsSpan(6));
        var chunk = new byte[8 + payload.Length];
        "EXIF"u8.CopyTo(chunk);
        WriteUInt32LittleEndian(chunk, 4, payload.Length);
        payload.CopyTo(chunk.AsSpan(8));

        var result = new byte[webp.Length + chunk.Length];
        webp.AsSpan(0, 12).CopyTo(result);
        chunk.CopyTo(result.AsSpan(12));
        webp.AsSpan(12).CopyTo(result.AsSpan(12 + chunk.Length));
        WriteUInt32LittleEndian(result, 4, result.Length - 8);
        return result;
    }

    private static byte[] BuildChunk(string type, byte[] payload)
    {
        var chunk = new byte[12 + payload.Length];
        WriteUInt32BigEndian(chunk, 0, payload.Length);
        for (var i = 0; i < 4; i++) chunk[4 + i] = (byte)type[i];
        payload.CopyTo(chunk.AsSpan(8));
        var crc = Crc32(chunk.AsSpan(4, 4 + payload.Length));
        WriteUInt32BigEndian(chunk, 8 + payload.Length, (int)crc);
        return chunk;
    }

    private static int FindIend(byte[] png)
    {
        for (var i = 8; i + 8 <= png.Length;)
        {
            var length = (png[i] << 24) | (png[i + 1] << 16) | (png[i + 2] << 8) | png[i + 3];
            if (png[i + 4] == 'I' && png[i + 5] == 'E' && png[i + 6] == 'N' && png[i + 7] == 'D') return i;
            i += 12 + length;
        }

        throw new InvalidOperationException("PNG 缺少 IEND");
    }

    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var value in data)
        {
            crc ^= value;
            for (var i = 0; i < 8; i++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            }
        }

        return ~crc;
    }

    private static void WriteUInt32BigEndian(byte[] target, int offset, int value)
    {
        target[offset] = (byte)(value >> 24);
        target[offset + 1] = (byte)(value >> 16);
        target[offset + 2] = (byte)(value >> 8);
        target[offset + 3] = (byte)value;
    }

    private static void WriteUInt32LittleEndian(byte[] target, int offset, int value)
    {
        target[offset] = (byte)value;
        target[offset + 1] = (byte)(value >> 8);
        target[offset + 2] = (byte)(value >> 16);
        target[offset + 3] = (byte)(value >> 24);
    }
}
