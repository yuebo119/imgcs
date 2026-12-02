using System.Buffers.Binary;
using ImgCs.Primitives.Memory;

namespace ImgCs.Codecs.Exr;

internal static class ExrEncoder
{
    private static readonly string[] ChannelNames = ["A", "B", "G", "R"];
    private static readonly int[] ChannelToComponent = [3, 2, 1, 0];

    public static bool TryEncode(
        ReadOnlySpan<float> rgba,
        int width,
        int height,
        int stride,
        ExrPixelType pixelType,
        ExrCompression compression,
        Span<byte> destination,
        out int bytesWritten,
        out EncodeError error)
    {
        bytesWritten = 0;
        if (width <= 0 || height <= 0 || stride < width * 4 ||
            rgba.Length < (long)stride * (height - 1) + width * 4L)
        {
            error = EncodeError.InvalidArgument;
            return false;
        }

        if (!DecodeOptions.Default.IsValid(width, height))
        {
            error = EncodeError.DimensionTooLarge;
            return false;
        }

        if (pixelType is not (ExrPixelType.Half or ExrPixelType.Float) ||
            compression is not (ExrCompression.None or ExrCompression.Rle or ExrCompression.Zips or ExrCompression.Zip))
        {
            error = EncodeError.UnsupportedFeature;
            return false;
        }

        var blockHeight = compression == ExrCompression.Zip ? 16 : 1;
        var blockCount = (height + blockHeight - 1) / blockHeight;
        var header = BuildHeader(width, height, pixelType, compression);
        var blocks = new List<byte[]>(blockCount);

        for (var block = 0; block < blockCount; block++)
        {
            var y = block * blockHeight;
            var rows = Math.Min(blockHeight, height - y);
            var rawSize = width * rows * 4 * (pixelType == ExrPixelType.Half ? 2 : 4);
            var rawBuffer = BufferPool.Rent(rawSize, out var raw);
            byte[]? compressedBuffer = null;
            try
            {
                FillRaw(raw, rgba, width, stride, y, rows, pixelType);

                ReadOnlySpan<byte> payload;
                if (compression == ExrCompression.None)
                {
                    payload = raw;
                }
                else if (compression == ExrCompression.Rle)
                {
                    var capacity = rawSize * 2 + 1;
                    var rle = BufferPool.Rent(capacity);
                    compressedBuffer = rle;
                    var length = ExrBlockCodec.EncodeRle(raw, rle.AsSpan(0, capacity));
                    payload = length >= 0 && length < rawSize ? rle.AsSpan(0, length) : raw;
                }
                else
                {
                    var transformedBuffer = BufferPool.Rent(rawSize, out var transformed);
                    var compressed = BufferPool.Rent(rawSize * 2 + 1024);
                    compressedBuffer = compressed;
                    int length;
                    try
                    {
                        ExrBlockCodec.ZipTransform(raw, transformed);
                        length = ExrBlockCodec.Deflate(transformed, compressed);
                    }
                    finally
                    {
                        BufferPool.Return(transformedBuffer);
                    }

                    payload = length > 0 && length < rawSize ? compressed.AsSpan(0, length) : raw;
                }

                var blockBytes = new byte[8 + payload.Length];
                BinaryPrimitives.WriteInt32LittleEndian(blockBytes, y);
                BinaryPrimitives.WriteInt32LittleEndian(blockBytes.AsSpan(4), payload.Length);
                payload.CopyTo(blockBytes.AsSpan(8));
                blocks.Add(blockBytes);
            }
            finally
            {
                BufferPool.Return(rawBuffer);
                if (compressedBuffer is not null)
                {
                    BufferPool.Return(compressedBuffer);
                }
            }
        }

        var tableLength = blockCount * 8;
        long total = header.Length + tableLength;
        foreach (var block in blocks)
        {
            total += block.Length;
        }

        if (total > int.MaxValue)
        {
            error = EncodeError.DimensionTooLarge;
            return false;
        }

        if (destination.Length < total)
        {
            bytesWritten = (int)total;
            error = EncodeError.BufferTooSmall;
            return false;
        }

        header.CopyTo(destination);
        long offset = header.Length + tableLength;
        for (var i = 0; i < blockCount; i++)
        {
            BinaryPrimitives.WriteInt64LittleEndian(destination[(header.Length + i * 8)..], offset);
            offset += blocks[i].Length;
        }

        var position = header.Length + tableLength;
        foreach (var block in blocks)
        {
            block.CopyTo(destination[position..]);
            position += block.Length;
        }

        bytesWritten = position;
        error = EncodeError.None;
        return true;
    }

    public static int GetMaxEncodedSize(int width, int height)
    {
        if (width <= 0 || height <= 0 || !DecodeOptions.Default.IsValid(width, height))
        {
            return 0;
        }

        var blockCount = (height + 15L) / 16;
        var raw = (long)width * height * 4 * 4;
        var bound = 4096L + blockCount * 16 + raw * 2 + 1024;
        return bound > int.MaxValue ? 0 : (int)bound;
    }

    private static void FillRaw(
        Span<byte> raw,
        ReadOnlySpan<float> rgba,
        int width,
        int stride,
        int y,
        int rows,
        ExrPixelType pixelType)
    {
        var position = 0;
        for (var row = 0; row < rows; row++)
        {
            var sourceRow = (y + row) * stride;
            for (var channel = 0; channel < 4; channel++)
            {
                var component = ChannelToComponent[channel];
                for (var x = 0; x < width; x++)
                {
                    var value = rgba[sourceRow + x * 4 + component];
                    if (pixelType == ExrPixelType.Half)
                    {
                        var bits = unchecked((ushort)BitConverter.HalfToInt16Bits((Half)value));
                        BinaryPrimitives.WriteUInt16LittleEndian(raw[position..], bits);
                        position += 2;
                    }
                    else
                    {
                        BinaryPrimitives.WriteSingleLittleEndian(raw[position..], value);
                        position += 4;
                    }
                }
            }
        }
    }

    private static byte[] BuildHeader(int width, int height, ExrPixelType pixelType, ExrCompression compression)
    {
        var buffer = new byte[4096];
        var position = 0;

        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(position), ExrConstants.Magic);
        position += 4;
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(position), ExrConstants.VersionNumber);
        position += 4;

        var channelValue = new byte[4 * 64];
        var channelPosition = 0;
        var pixelTypeValue = pixelType == ExrPixelType.Half ? ExrConstants.PixelTypeHalf : ExrConstants.PixelTypeFloat;
        foreach (var name in ChannelNames)
        {
            WriteCString(channelValue, ref channelPosition, name);
            BinaryPrimitives.WriteInt32LittleEndian(channelValue.AsSpan(channelPosition), pixelTypeValue);
            channelPosition += 4;
            channelValue[channelPosition++] = 0;
            channelValue[channelPosition++] = 0;
            channelValue[channelPosition++] = 0;
            channelValue[channelPosition++] = 0;
            BinaryPrimitives.WriteInt32LittleEndian(channelValue.AsSpan(channelPosition), 1);
            channelPosition += 4;
            BinaryPrimitives.WriteInt32LittleEndian(channelValue.AsSpan(channelPosition), 1);
            channelPosition += 4;
        }

        // chlist 以空名称（单字节 0）结束。
        channelValue[channelPosition++] = 0;

        WriteAttribute(buffer, ref position, "channels", "chlist", channelValue.AsSpan(0, channelPosition));

        var compressionValue = new byte[1] { (byte)compression };
        WriteAttribute(buffer, ref position, "compression", "compression", compressionValue);

        var window = new byte[16];
        BinaryPrimitives.WriteInt32LittleEndian(window, 0);
        BinaryPrimitives.WriteInt32LittleEndian(window.AsSpan(4), 0);
        BinaryPrimitives.WriteInt32LittleEndian(window.AsSpan(8), width - 1);
        BinaryPrimitives.WriteInt32LittleEndian(window.AsSpan(12), height - 1);
        WriteAttribute(buffer, ref position, "dataWindow", "box2i", window);
        WriteAttribute(buffer, ref position, "displayWindow", "box2i", window);

        WriteAttribute(buffer, ref position, "lineOrder", "lineOrder", [0]);

        var pixelAspect = new byte[4];
        BinaryPrimitives.WriteSingleLittleEndian(pixelAspect, 1f);
        WriteAttribute(buffer, ref position, "pixelAspectRatio", "float", pixelAspect);

        var screenCenter = new byte[8];
        BinaryPrimitives.WriteSingleLittleEndian(screenCenter, 0f);
        BinaryPrimitives.WriteSingleLittleEndian(screenCenter.AsSpan(4), 0f);
        WriteAttribute(buffer, ref position, "screenWindowCenter", "v2f", screenCenter);

        var screenWidth = new byte[4];
        BinaryPrimitives.WriteSingleLittleEndian(screenWidth, 1f);
        WriteAttribute(buffer, ref position, "screenWindowWidth", "float", screenWidth);

        buffer[position++] = 0;
        return buffer.AsSpan(0, position).ToArray();
    }

    private static void WriteAttribute(byte[] buffer, ref int position, string name, string type, ReadOnlySpan<byte> value)
    {
        WriteCString(buffer, ref position, name);
        WriteCString(buffer, ref position, type);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(position), value.Length);
        position += 4;
        value.CopyTo(buffer.AsSpan(position));
        position += value.Length;
    }

    private static void WriteCString(byte[] buffer, ref int position, string value)
    {
        foreach (var c in value)
        {
            buffer[position++] = (byte)c;
        }

        buffer[position++] = 0;
    }
}
