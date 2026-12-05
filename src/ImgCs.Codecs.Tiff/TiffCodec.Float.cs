// TIFF 浮点编码（RGB float 条带，可选 Deflate）。从 TiffCodec.cs 拆出（file-size 门禁），逻辑未变。
using System.Buffers.Binary;
using ImgCs.Primitives.Memory;

namespace ImgCs.Codecs.Tiff;

internal static partial class TiffCodec
{
    /// <summary>浮点 TIFF 编码：RGB float 条带，可选 Deflate。</summary>
    public static bool TryEncodeFloat(
        ReadOnlySpan<float> rgba,
        int width,
        int height,
        int sourceStride,
        in TiffFloatEncodeOptions options,
        Span<byte> destination,
        out int bytesWritten,
        out EncodeError error)
    {
        bytesWritten = 0;
        error = EncodeError.None;
        if (width <= 0 || height <= 0 || sourceStride < width * 4)
        {
            error = EncodeError.InvalidArgument;
            return false;
        }

        // 短源必须显式拒绝：逐行 Slice 会在中途抛 ArgumentOutOfRange，调用方拿不到错误码。
        if (rgba.Length < ((long)sourceStride * (height - 1)) + (width * 4L))
        {
            error = EncodeError.InvalidArgument;
            return false;
        }

        if (!ImageSizeLimits.IsValid(width, height))
        {
            error = EncodeError.DimensionTooLarge;
            return false;
        }

        if (options.Compression is not (TiffCompression.None or TiffCompression.Deflate))
        {
            error = EncodeError.UnsupportedFeature;
            return false;
        }

        var rowBytes = width * 12;
        var rawBytes = rowBytes * height;
        const int entryCount = 11;
        const int ifdOffset = 8;
        var ifdBytes = 2 + entryCount * 12 + 4;
        var bitsOffset = ifdOffset + ifdBytes;
        var formatOffset = bitsOffset + 6;
        var pixelOffset = formatOffset + 6;

        byte[]? raw = null;
        byte[]? compressed = null;
        try
        {
            var rawSpan = (raw = BufferPool.Rent(rawBytes)).AsSpan(0, rawBytes);
            for (var y = 0; y < height; y++)
            {
                var sourceRow = rgba.Slice(y * sourceStride, width * 4);
                var targetRow = rawSpan.Slice(y * rowBytes, rowBytes);
                for (var x = 0; x < width; x++)
                {
                    var s = x * 4;
                    var d = x * 12;
                    BinaryPrimitives.WriteInt32LittleEndian(targetRow[d..], BitConverter.SingleToInt32Bits(sourceRow[s]));
                    BinaryPrimitives.WriteInt32LittleEndian(targetRow[(d + 4)..], BitConverter.SingleToInt32Bits(sourceRow[s + 1]));
                    BinaryPrimitives.WriteInt32LittleEndian(targetRow[(d + 8)..], BitConverter.SingleToInt32Bits(sourceRow[s + 2]));
                }
            }

            ReadOnlySpan<byte> pixelData = rawSpan;
            var compression = 1;
            var compressedLength = 0;
            if (options.Compression == TiffCompression.Deflate)
            {
                compression = 8;
                compressed = Deflate(rawSpan, out compressedLength);
                pixelData = compressed.AsSpan(0, compressedLength);
            }

            var total = pixelOffset + pixelData.Length;
            if (destination.Length < total)
            {
                bytesWritten = total;
                error = EncodeError.DestinationTooSmall;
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
            WriteEntry(destination, cursor, 339, 3, 3, formatOffset);
            BinaryPrimitives.WriteInt32LittleEndian(destination[(ifdOffset + 2 + (entryCount * 12))..], 0);

            for (var i = 0; i < 3; i++)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(destination[(bitsOffset + (i * 2))..], 32);
                BinaryPrimitives.WriteUInt16LittleEndian(destination[(formatOffset + (i * 2))..], 3);
            }

            pixelData.CopyTo(destination[pixelOffset..]);
            bytesWritten = total;
            return true;
        }
        finally
        {
            if (raw is not null) BufferPool.Return(raw);
            if (compressed is not null) BufferPool.Return(compressed);
        }
    }
}
