// TIFF 编解码（Adobe TIFF 6.0）：条带与平铺、无压缩/LZW/Deflate/PackBits、Predictor 1/2、灰度/RGB/调色板/Alpha。
// Orientation 2 至 8、BigTIFF、多页显式拒绝（format-scope 2.1）。
using System.Buffers;
using System.Buffers.Binary;
using ImgCs.Core;
using ImgCs.Core.Memory;
using ImgCs.Core.Pixels;

namespace ImgCs.Codecs.Tiff;

internal static class TiffCodec
{
    public static bool TryDecode(in DecodeRequest request, out DecodeResult result)
    {
        if (!TiffParser.TryParse(request.Input, out var file, out var error))
        {
            result = DecodeResult.Failure(error);
            return false;
        }

        var info = new ImageInfo(ImageFormat.Tiff, file.Width, file.Height, (byte)file.BitsPerSample, file.HasAlpha, isInterlaced: false);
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

        var decoded = TiffDecoder.TryDecode(file, request.Input, destination.Pixels, destination.Stride, out error);
        result = decoded ? new DecodeResult(info, DecodeError.None, allocatedRgba) : DecodeResult.Failure(error);
        return decoded;
    }

    // w×h×3 × 2：Deflate 档的不可压缩膨胀上界（literal 最深 15 bit ≈ 1.875×；白噪声实测产物 7.78 MB 曾超旧上界 6.22 MB，靠池桶对齐掩盖）。无压缩档原始就是 w×h×3。
    public static int GetMaxEncodedSize(int width, int height) => 8 + 64 * 12 + 4 + width * height * 3 * 2 + 1024;

    public static bool TryEncode(in EncodeRequest<TiffEncodeOptions> request, out EncodeResult result)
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

    private static bool EncodeCore(in EncodeRequest<TiffEncodeOptions> request, out int bytesWritten, out EncodeError error)
    {
        bytesWritten = 0;
        error = EncodeError.None;
        var rgba = request.Source.Pixels;
        var width = request.Source.Width;
        var height = request.Source.Height;
        var sourceStride = request.Source.Stride;
        var options = request.Options;
        var destination = request.Destination;

        var rowBytes = width * 3;
        var rawBytes = rowBytes * height;

        // 布局：头 8 + IFD(2+10*12+4) + 位深数组 6 + 像素数据（末段长度因压缩档而异，前段与压缩无关）
        const int entryCount = 10;
        const int ifdOffset = 8;
        const int ifdBytes = 2 + entryCount * 12 + 4;
        const int bitsOffset = ifdOffset + ifdBytes;
        const int pixelOffset = bitsOffset + 6;

        // 无压缩档的像素数据长度已知（w×h×3），调用方缓冲放得下时直接写目标，
        // 省掉 raw 中转与整产物一次拷贝（1920×1080 为 6.22 MB）。Deflate/LZW 档必须先有完整 raw 才能压缩，不适用。
        if (options.Compression is not (TiffCompression.None or TiffCompression.Deflate or TiffCompression.Lzw))
        {
            bytesWritten = 0;
            error = EncodeError.UnsupportedFeature;
            return false;
        }

        var direct = options.Compression == TiffCompression.None && destination.Length >= pixelOffset + rawBytes;

        byte[]? raw = null;
        byte[]? compressed = null;
        try
        {
            Span<byte> rawSpan = direct
                ? destination.Slice(pixelOffset, rawBytes)
                : (raw = ArrayPool<byte>.Shared.Rent(rawBytes)).AsSpan(0, rawBytes);
            PixelOps.RgbaToRgb(rgba, sourceStride, rawSpan, rowBytes, width, height);

            ReadOnlySpan<byte> pixelData = rawSpan;
            var compression = 1;
            var compressedLength = 0;
            if (options.Compression == TiffCompression.Deflate)
            {
                compression = 8;
                compressed = Deflate(rawSpan, out compressedLength);
                pixelData = compressed.AsSpan(0, compressedLength);
            }
            else if (options.Compression == TiffCompression.Lzw)
            {
                compression = 5;
                compressed = TiffLzwEncoder.Encode(rawSpan, out compressedLength);
                pixelData = compressed.AsSpan(0, compressedLength);
            }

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
            // 直写态像素已经落在 destination[pixelOffset..]，再拷一次会自己覆盖自己
            if (!direct) pixelData.CopyTo(destination[pixelOffset..]);

            bytesWritten = total;
            return true;
        }
        finally
        {
            if (raw is not null) ArrayPool<byte>.Shared.Return(raw);
            if (compressed is not null) BufferPool.Return(compressed);
        }
    }

    private static byte[] Deflate(ReadOnlySpan<byte> raw, out int length) => ZlibCompressor.Compress(raw, out length);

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
