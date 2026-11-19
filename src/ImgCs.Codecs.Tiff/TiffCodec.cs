// TIFF 编解码（Adobe TIFF 6.0）：条带与平铺、无压缩/LZW/Deflate/PackBits、Predictor 1/2、灰度/RGB/调色板/Alpha。
// Orientation 2 至 8、BigTIFF、多页显式拒绝（format-scope 2.1）。
using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using ImgCs.Core.Memory;

namespace ImgCs.Codecs.Tiff;

internal static class TiffCodec
{
    public static bool TryReadInfo(ReadOnlySpan<byte> data, out ImageInfo info, out DecodeError error)
    {
        info = default;
        if (!TiffParser.TryParse(data, out var file, out error)) return false;

        info = new ImageInfo(ImageFormat.Tiff, file.Width, file.Height, (byte)file.BitsPerSample, file.HasAlpha, isInterlaced: false);
        return true;
    }

    public static bool TryDecodeInto(ReadOnlySpan<byte> data, Span<byte> destination, int stride, out ImageInfo info, out DecodeError error)
    {
        info = default;
        if (!TiffParser.TryParse(data, out var file, out error)) return false;

        info = new ImageInfo(ImageFormat.Tiff, file.Width, file.Height, (byte)file.BitsPerSample, file.HasAlpha, isInterlaced: false);

        var required = (long)stride * (file.Height - 1) + file.Width * 4L;
        if (stride < file.Width * 4 || destination.Length < required)
        {
            error = DecodeError.DestinationTooSmall;
            return false;
        }

        return TiffDecoder.TryDecode(file, data, destination, stride, out error);
    }

    // w×h×3 × 2：Deflate 档的不可压缩膨胀上界（literal 最深 15 bit ≈ 1.875×；白噪声实测产物 7.78 MB 曾超旧上界 6.22 MB，靠池桶对齐掩盖）。无压缩档原始就是 w×h×3。
    public static int GetMaxEncodedSize(int width, int height) => 8 + 64 * 12 + 4 + width * height * 3 * 2 + 1024;

    public static bool TryEncode(ReadOnlySpan<byte> rgba, int width, int height, int sourceStride, TiffEncodeOptions options, Span<byte> destination, out int bytesWritten, out EncodeError error)
    {
        bytesWritten = 0;
        error = EncodeError.None;

        var rowBytes = width * 3;
        var rawBytes = rowBytes * height;
        var raw = ArrayPool<byte>.Shared.Rent(rawBytes);
        byte[]? compressed = null;
        try
        {
            for (var y = 0; y < height; y++)
            {
                var source = rgba.Slice(y * sourceStride, width * 4);
                for (var x = 0; x < width; x++)
                {
                    raw[y * rowBytes + x * 3] = source[x * 4];
                    raw[y * rowBytes + x * 3 + 1] = source[x * 4 + 1];
                    raw[y * rowBytes + x * 3 + 2] = source[x * 4 + 2];
                }
            }

            ReadOnlySpan<byte> pixelData = raw.AsSpan(0, rawBytes);
            var compression = 1;
            var compressedLength = 0;
            if (options.UseDeflate)
            {
                compression = 8;
                compressed = Deflate(raw.AsSpan(0, rawBytes), out compressedLength);
                pixelData = compressed.AsSpan(0, compressedLength);
            }

            // 布局：头 8 + IFD(2+11*12+4) + 位深数组 6 + 像素数据
            const int entryCount = 10;
            var ifdOffset = 8;
            var ifdBytes = 2 + entryCount * 12 + 4;
            var bitsOffset = ifdOffset + ifdBytes;
            var pixelOffset = bitsOffset + 6;
            var total = pixelOffset + pixelData.Length;

            if (destination.Length < total)
            {
                bytesWritten = total;
                error = EncodeError.BufferTooSmall;
                return false;
            }

            destination[0] = (byte)'I';
            destination[1] = (byte)'I';
            BinaryPrimitives.WriteUInt16LittleEndian(destination[2..], 42);
            BinaryPrimitives.WriteInt32LittleEndian(destination[4..], ifdOffset);

            BinaryPrimitives.WriteUInt16LittleEndian(destination[ifdOffset..], entryCount);
            var cursor = ifdOffset + 2;
            cursor = WriteEntry(destination, cursor, 256, 3, 1, width);
            cursor = WriteEntry(destination, cursor, 257, 3, 1, height);
            cursor = WriteEntry(destination, cursor, 258, 3, 3, bitsOffset);
            cursor = WriteEntry(destination, cursor, 259, 3, 1, compression);
            cursor = WriteEntry(destination, cursor, 262, 3, 1, 2);
            cursor = WriteEntry(destination, cursor, 273, 4, 1, pixelOffset);
            cursor = WriteEntry(destination, cursor, 277, 3, 1, 3);
            cursor = WriteEntry(destination, cursor, 278, 3, 1, height);
            cursor = WriteEntry(destination, cursor, 279, 4, 1, pixelData.Length);
            cursor = WriteEntry(destination, cursor, 284, 3, 1, 1);
            BinaryPrimitives.WriteInt32LittleEndian(destination[(ifdOffset + 2 + entryCount * 12)..], 0);

            BinaryPrimitives.WriteUInt16LittleEndian(destination[bitsOffset..], 8);
            BinaryPrimitives.WriteUInt16LittleEndian(destination[(bitsOffset + 2)..], 8);
            BinaryPrimitives.WriteUInt16LittleEndian(destination[(bitsOffset + 4)..], 8);
            pixelData.CopyTo(destination[pixelOffset..]);

            bytesWritten = total;
            return true;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(raw);
            if (compressed is not null) BufferPool.Return(compressed);
        }
    }

    private static byte[] Deflate(ReadOnlySpan<byte> raw, out int length)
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

    private static int WriteEntry(Span<byte> data, int offset, ushort tag, ushort type, int count, int value)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(data[offset..], tag);
        BinaryPrimitives.WriteUInt16LittleEndian(data[(offset + 2)..], type);
        BinaryPrimitives.WriteInt32LittleEndian(data[(offset + 4)..], count);
        if (type == 3 && count == 1)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(data[(offset + 8)..], (ushort)value);
        }
        else
        {
            BinaryPrimitives.WriteInt32LittleEndian(data[(offset + 8)..], value);
        }

        return offset + 12;
    }
}
