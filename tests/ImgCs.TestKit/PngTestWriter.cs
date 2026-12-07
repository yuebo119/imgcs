using System.Buffers.Binary;
using ImgCs.Core;

namespace ImgCs.TestKit;

/// <summary>
/// 手工构造 PNG 流的测试辅助。产品路径不用；用于构造本库编码器产不出的变体
/// （16 位真彩、缺 PLTE 的调色板流等）。
/// </summary>
public static class PngTestWriter
{
    /// <summary>PNG 8 字节签名。</summary>
    public static ReadOnlySpan<byte> Signature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>
    /// 16 位 RGBA（colorType 6、bitDepth 16）PNG 流。每行滤波类型为 None，
    /// 样本含非零低字节，因此「降到 8 位」会实际丢信息，可用来验证精度相关行为。
    /// </summary>
    public static byte[] Build16BitRgba(int width, int height)
    {
        var raw = new byte[height * (1 + width * 8)];
        var offset = 0;
        for (var y = 0; y < height; y++)
        {
            raw[offset++] = 0; // filter: None
            for (var x = 0; x < width; x++)
            {
                BinaryPrimitives.WriteUInt16BigEndian(raw.AsSpan(offset), (ushort)(0x1200 + (x * 0x0101)));
                offset += 2;
                BinaryPrimitives.WriteUInt16BigEndian(raw.AsSpan(offset), (ushort)(0x3400 + (y * 0x0101)));
                offset += 2;
                BinaryPrimitives.WriteUInt16BigEndian(raw.AsSpan(offset), 0x5678);
                offset += 2;
                BinaryPrimitives.WriteUInt16BigEndian(raw.AsSpan(offset), 0xFFFF);
                offset += 2;
            }
        }

        var compressed = ZlibCompressor.Compress(raw, out var compressedLength);

        using var stream = new MemoryStream();
        stream.Write(Signature);
        WriteChunk(stream, "IHDR"u8, ihdr =>
        {
            BinaryPrimitives.WriteUInt32BigEndian(ihdr, (uint)width);
            BinaryPrimitives.WriteUInt32BigEndian(ihdr[4..], (uint)height);
            ihdr[8] = 16;  // bit depth
            ihdr[9] = 6;   // color type: RGBA
            ihdr[10] = 0;  // compression
            ihdr[11] = 0;  // filter
            ihdr[12] = 0;  // interlace
        });
        WriteChunk(stream, "IDAT"u8, compressed.AsSpan(0, compressedLength));
        WriteChunk(stream, "IEND"u8, ReadOnlySpan<byte>.Empty);
        return stream.ToArray();
    }

    /// <summary>
    /// 16 位灰度（colorType 0、bitDepth 16）PNG 流，按给定样本值逐像素写入，用于验证降位舍入。
    /// </summary>
    public static byte[] Build16BitGray(int width, int height, IReadOnlyList<ushort> values)
    {
        if (values.Count != width * height) throw new ArgumentException("样本数必须等于宽 × 高", nameof(values));
        var raw = new byte[height * (1 + width * 2)];
        var offset = 0;
        for (var y = 0; y < height; y++)
        {
            raw[offset++] = 0; // filter: None
            for (var x = 0; x < width; x++)
            {
                BinaryPrimitives.WriteUInt16BigEndian(raw.AsSpan(offset), values[(y * width) + x]);
                offset += 2;
            }
        }

        var compressed = ZlibCompressor.Compress(raw, out var compressedLength);
        using var stream = new MemoryStream();
        stream.Write(Signature);
        WriteChunk(stream, "IHDR"u8, ihdr =>
        {
            BinaryPrimitives.WriteUInt32BigEndian(ihdr, (uint)width);
            BinaryPrimitives.WriteUInt32BigEndian(ihdr[4..], (uint)height);
            ihdr[8] = 16;  // bit depth
            ihdr[9] = 0;   // color type: grayscale
            ihdr[10] = 0;
            ihdr[11] = 0;
            ihdr[12] = 0;
        });
        WriteChunk(stream, "IDAT"u8, compressed.AsSpan(0, compressedLength));
        WriteChunk(stream, "IEND"u8, ReadOnlySpan<byte>.Empty);
        return stream.ToArray();
    }

    /// <summary>写一个 PNG chunk，长度与 CRC 由本方法计算。</summary>
    public static void WriteChunk(Stream stream, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(length, (uint)data.Length);
        stream.Write(length);
        stream.Write(type);
        stream.Write(data);
        Span<byte> crc = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crc, Crc32.Compute(type, data));
        stream.Write(crc);
    }

    /// <summary>写一个 13 字节 payload 的 chunk（IHDR 专用形态）。</summary>
    public static void WriteChunk(Stream stream, ReadOnlySpan<byte> type, Action<Span<byte>> write)
    {
        var data = new byte[13];
        write(data);
        WriteChunk(stream, type, data);
    }
}
