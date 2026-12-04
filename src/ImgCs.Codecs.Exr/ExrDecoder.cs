using System.Buffers.Binary;
using ImgCs.Primitives.Memory;

namespace ImgCs.Codecs.Exr;

internal static class ExrDecoder
{
    public static bool TryDecode(ReadOnlySpan<byte> data, ExrHeader header, Span<float> destination, int stride, out DecodeError error)
    {
        if (stride < header.Width * 4 ||
            destination.Length < (long)stride * (header.Height - 1) + header.Width * 4L)
        {
            error = DecodeError.DestinationTooSmall;
            return false;
        }

        for (var block = 0; block < header.BlockCount; block++)
        {
            var offset = header.Offsets[block];
            if (offset < 0 || offset + 8 > data.Length)
            {
                error = DecodeError.InvalidData;
                return false;
            }

            var offsetInt = (int)offset;
            var y = BinaryPrimitives.ReadInt32LittleEndian(data[offsetInt..]);
            var dataSize = BinaryPrimitives.ReadInt32LittleEndian(data[(offsetInt + 4)..]);
            if (dataSize < 0 || (long)offsetInt + 8 + dataSize > data.Length)
            {
                error = DecodeError.Truncated;
                return false;
            }

            var payload = data.Slice(offsetInt + 8, dataSize);
            var rowOffset = y - header.YMin;
            if (rowOffset < 0 || rowOffset >= header.Height)
            {
                error = DecodeError.InvalidData;
                return false;
            }

            var rows = header.Compression == ExrConstants.CompressionZip
                ? Math.Min(16, header.YMax - y + 1)
                : 1;
            if (rows <= 0 || rowOffset + rows > header.Height)
            {
                error = DecodeError.InvalidData;
                return false;
            }

            var rawSize = ComputeRawSize(header, rows);
            if (rawSize <= 0)
            {
                error = DecodeError.DimensionTooLarge;
                return false;
            }

            using var rawOwner = new PooledBuffer(rawSize);
            var raw = rawOwner.View;
            using var temporaryOwner = new PooledBuffer(rawSize);
            if (!DecompressBlock(payload, raw, temporaryOwner.View, rawSize, header.Compression, dataSize, out var effectiveRaw, out error))
            {
                return false;
            }

            if (!ScatterBlock(header, effectiveRaw, rowOffset, rows, destination, stride, out error))
            {
                return false;
            }
        }

        error = DecodeError.None;
        return true;
    }

    private static int ComputeRawSize(ExrHeader header, int rows)
    {
        long bytesPerPixel = 0;
        foreach (var channel in header.Channels)
        {
            bytesPerPixel += channel.BytesPerSample;
        }

        var size = (long)header.Width * rows * bytesPerPixel;
        return size <= int.MaxValue ? (int)size : 0;
    }

    private static bool DecompressBlock(
        ReadOnlySpan<byte> payload,
        Span<byte> raw,
        Span<byte> temporary,
        int rawSize,
        int compression,
        int dataSize,
        out Span<byte> result,
        out DecodeError error)
    {
        result = raw;
        if (compression == ExrConstants.CompressionNone)
        {
            if (dataSize != rawSize)
            {
                error = DecodeError.InvalidData;
                return false;
            }

            payload.CopyTo(raw);
            error = DecodeError.None;
            return true;
        }

        // OpenEXR 在压缩不划算时直接存原始块；此时 dataSize 等于 rawSize。
        if (dataSize == rawSize)
        {
            payload.CopyTo(raw);
            error = DecodeError.None;
            return true;
        }

        if (dataSize > rawSize)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        if (compression == ExrConstants.CompressionRle)
        {
            if (!ExrBlockCodec.TryDecompressRle(payload, raw))
            {
                error = DecodeError.InvalidData;
                return false;
            }

            error = DecodeError.None;
            return true;
        }

        if (!ExrBlockCodec.TryInflate(payload, raw))
        {
            error = DecodeError.InvalidData;
            return false;
        }

        // T-R02：去重排结果留在 temporary，不回拷 raw，ScatterBlock 直接消费。
        if (!ExrBlockCodec.TryZipInverse(raw, temporary))
        {
            error = DecodeError.InvalidData;
            return false;
        }

        result = temporary[..rawSize];
        error = DecodeError.None;
        return true;
    }

    private static bool ScatterBlock(
        ExrHeader header,
        ReadOnlySpan<byte> raw,
        int rowOffset,
        int rows,
        Span<float> destination,
        int stride,
        out DecodeError error)
    {
        var rawOffset = 0;
        for (var row = 0; row < rows; row++)
        {
            var destinationRow = (rowOffset + row) * stride;
            for (var x = 0; x < header.Width; x++)
            {
                destination[destinationRow + x * 4 + 3] = 1f;
            }

            for (var c = 0; c < header.Channels.Length; c++)
            {
                var channel = header.Channels[c];
                var component = c == header.RIndex ? 0
                    : c == header.GIndex ? 1
                    : c == header.BIndex ? 2
                    : c == header.AIndex ? 3
                    : -1;

                for (var x = 0; x < header.Width; x++)
                {
                    if (rawOffset + channel.BytesPerSample > raw.Length)
                    {
                        error = DecodeError.Truncated;
                        return false;
                    }

                    if (component >= 0)
                    {
                        destination[destinationRow + x * 4 + component] = ReadSample(raw[rawOffset..], channel.PixelType);
                    }

                    rawOffset += channel.BytesPerSample;
                }
            }
        }

        error = DecodeError.None;
        return true;
    }

    private static float ReadSample(ReadOnlySpan<byte> data, int pixelType) => pixelType switch
    {
        ExrConstants.PixelTypeHalf => (float)BitConverter.UInt16BitsToHalf(BinaryPrimitives.ReadUInt16LittleEndian(data)),
        ExrConstants.PixelTypeFloat => BinaryPrimitives.ReadSingleLittleEndian(data),
        ExrConstants.PixelTypeUint => BinaryPrimitives.ReadUInt32LittleEndian(data),
        _ => 0f,
    };
}
