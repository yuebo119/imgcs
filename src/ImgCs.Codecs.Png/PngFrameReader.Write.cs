// APNG 帧重建成完整 PNG 流：签名 + IHDR + PLTE/tRNS + IDAT + IEND。
// 从 PngFrameReader.cs 拆出（file-size 门禁），逻辑未变。
using ImgCs.Core;
using ImgCs.Primitives.Memory;

namespace ImgCs.Codecs.Png;

internal static partial class PngFrameReader
{
    /// <summary>
    /// 把一帧的压缩数据重建成完整 PNG 流：签名 + IHDR（帧尺寸）+ PLTE/tRNS（若画布有）+ IDAT + IEND。
    /// 复用既有解码器，避免为子帧单独写一条反滤波与展开路径。
    /// </summary>
    private static bool TryBuildSubImagePng(
        int frameWidth,
        int frameHeight,
        int bitDepth,
        int colorType,
        int interlace,
        byte[] palette,
        byte[] transparency,
        ReadOnlySpan<byte> compressed,
        out byte[] png,
        out int pngLength,
        out DecodeError error)
    {
        png = [];
        pngLength = 0;
        error = DecodeError.None;

        var paletteBytes = colorType == 3 ? palette.Length : 0;
        var transparencyBytes = transparency.Length > 0 ? transparency.Length : 0;
        var total = 8 + (12 + 13) // 签名 + IHDR
                    + (paletteBytes > 0 ? 12 + paletteBytes : 0)
                    + (transparencyBytes > 0 ? 12 + transparencyBytes : 0)
                    + 12 + compressed.Length // IDAT
                    + 12;                    // IEND

        var buffer = BufferPool.Rent(total);
        var position = 0;

        ReadOnlySpan<byte> signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        signature.CopyTo(buffer);
        position += 8;

        // IHDR
        position = WriteChunkHeader(buffer, position, 13, IhdrType);
        WriteUInt32Big(buffer, position, (uint)frameWidth);
        WriteUInt32Big(buffer, position + 4, (uint)frameHeight);
        buffer[position + 8] = (byte)bitDepth;
        buffer[position + 9] = (byte)colorType;
        buffer[position + 10] = 0; // 压缩方法
        buffer[position + 11] = 0; // 滤波方法
        buffer[position + 12] = (byte)interlace;
        position += 13;
        position = WriteChunkCrc(buffer, position - 13 - 4, 13);

        if (paletteBytes > 0)
        {
            position = WriteChunkHeader(buffer, position, paletteBytes, PlteType);
            palette.CopyTo(buffer.AsSpan(position));
            position += paletteBytes;
            position = WriteChunkCrc(buffer, position - paletteBytes - 4, paletteBytes);
        }

        if (transparencyBytes > 0)
        {
            position = WriteChunkHeader(buffer, position, transparencyBytes, TrnsType);
            transparency.CopyTo(buffer.AsSpan(position));
            position += transparencyBytes;
            position = WriteChunkCrc(buffer, position - transparencyBytes - 4, transparencyBytes);
        }

        position = WriteChunkHeader(buffer, position, compressed.Length, IdatType);
        compressed.CopyTo(buffer.AsSpan(position));
        position += compressed.Length;
        position = WriteChunkCrc(buffer, position - compressed.Length - 4, compressed.Length);

        position = WriteChunkHeader(buffer, position, 0, IendType);
        position = WriteChunkCrc(buffer, position - 4, 0);

        png = buffer;
        pngLength = total;
        return true;
    }

    private const uint IhdrType = 0x49484452;
    private const uint PlteType = 0x504C5445;
    private const uint TrnsType = 0x74524E53;
    private const uint IdatType = 0x49444154;
    private const uint IendType = 0x49454E44;

    private static int WriteChunkHeader(byte[] buffer, int position, int length, uint type)
    {
        WriteUInt32Big(buffer, position, (uint)length);
        WriteUInt32Big(buffer, position + 4, type);
        return position + 8;
    }

    /// <summary>从 <paramref name="typeOffset"/> 开始（type + data）计算 CRC 并写入。</summary>
    private static int WriteChunkCrc(byte[] buffer, int typeOffset, int dataLength)
    {
        var crc = Crc32.Compute(buffer.AsSpan(typeOffset, 4 + dataLength));
        WriteUInt32Big(buffer, typeOffset + 4 + dataLength, crc);
        return typeOffset + 8 + dataLength;
    }

    private static void WriteUInt32Big(byte[] buffer, int offset, uint value)
    {
        buffer[offset] = (byte)(value >> 24);
        buffer[offset + 1] = (byte)(value >> 16);
        buffer[offset + 2] = (byte)(value >> 8);
        buffer[offset + 3] = (byte)value;
    }
}
