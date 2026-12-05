using System.Buffers.Binary;

namespace ImgCs.Codecs.Icon;

/// <summary>ICO/CUR 容器写出。条目载荷由调用方（门面）用 PNG 编码器生成。</summary>
internal static class IconEncoder
{
    public const int DirectorySize = 6;
    public const int EntrySize = 16;
    public const int ContainerOverhead = DirectorySize + EntrySize;

    public static int MultiOverhead(int count) => DirectorySize + count * EntrySize;

    /// <summary>多尺寸容器写出：条目表 + 各帧 PNG 载荷。</summary>
    public static bool TryWriteMulti(
        ReadOnlySpan<IconEncodedFrame> frames,
        bool isCursor,
        Span<byte> destination,
        out int bytesWrittenOrRequired,
        out EncodeError error)
    {
        bytesWrittenOrRequired = 0;

        if (frames.Length is < 1 or > 256)
        {
            error = EncodeError.InvalidArgument;
            return false;
        }

        var total = (long)MultiOverhead(frames.Length);
        for (var i = 0; i < frames.Length; i++)
        {
            var frame = frames[i];
            if (frame.PngLength <= 0 || frame.PngLength > frame.Png.Length ||
                frame.Width is < 1 or > 256 || frame.Height is < 1 or > 256)
            {
                error = EncodeError.InvalidArgument;
                return false;
            }

            if (isCursor && (frame.HotspotX < 0 || frame.HotspotX >= frame.Width ||
                             frame.HotspotY < 0 || frame.HotspotY >= frame.Height))
            {
                error = EncodeError.InvalidArgument;
                return false;
            }

            total += frame.PngLength;
        }

        if (total > int.MaxValue)
        {
            error = EncodeError.DimensionTooLarge;
            return false;
        }

        if (destination.Length < total)
        {
            bytesWrittenOrRequired = (int)total;
            error = EncodeError.DestinationTooSmall;
            return false;
        }

        BinaryPrimitives.WriteUInt16LittleEndian(destination, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(destination[2..], isCursor ? (ushort)2 : (ushort)1);
        BinaryPrimitives.WriteUInt16LittleEndian(destination[4..], (ushort)frames.Length);

        var payloadOffset = MultiOverhead(frames.Length);
        for (var i = 0; i < frames.Length; i++)
        {
            var frame = frames[i];
            var entry = DirectorySize + i * EntrySize;
            destination[entry] = frame.Width == 256 ? (byte)0 : (byte)frame.Width;
            destination[entry + 1] = frame.Height == 256 ? (byte)0 : (byte)frame.Height;
            destination[entry + 2] = 0;
            destination[entry + 3] = 0;
            BinaryPrimitives.WriteUInt16LittleEndian(destination[(entry + 4)..], isCursor ? (ushort)frame.HotspotX : (ushort)1);
            BinaryPrimitives.WriteUInt16LittleEndian(destination[(entry + 6)..], isCursor ? (ushort)frame.HotspotY : (ushort)32);
            BinaryPrimitives.WriteInt32LittleEndian(destination[(entry + 8)..], frame.PngLength);
            BinaryPrimitives.WriteInt32LittleEndian(destination[(entry + 12)..], payloadOffset);
            frame.Png.AsSpan(0, frame.PngLength).CopyTo(destination[payloadOffset..]);
            payloadOffset += frame.PngLength;
        }

        bytesWrittenOrRequired = (int)total;
        error = EncodeError.None;
        return true;
    }


    public static bool TryWrite(
        ReadOnlySpan<byte> pngPayload,
        int width,
        int height,
        int hotspotX,
        int hotspotY,
        bool isCursor,
        Span<byte> destination,
        out int bytesWrittenOrRequired,
        out EncodeError error)
    {
        bytesWrittenOrRequired = 0;

        if (pngPayload.Length == 0 || width is < 1 or > 256 || height is < 1 or > 256)
        {
            error = EncodeError.InvalidArgument;
            return false;
        }

        if (isCursor && (hotspotX < 0 || hotspotX >= width || hotspotY < 0 || hotspotY >= height))
        {
            error = EncodeError.InvalidArgument;
            return false;
        }

        var required = ContainerOverhead + pngPayload.Length;
        if (destination.Length < required)
        {
            bytesWrittenOrRequired = required;
            error = EncodeError.DestinationTooSmall;
            return false;
        }

        BinaryPrimitives.WriteUInt16LittleEndian(destination, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(destination[2..], isCursor ? (ushort)2 : (ushort)1);
        BinaryPrimitives.WriteUInt16LittleEndian(destination[4..], 1);
        destination[6] = width == 256 ? (byte)0 : (byte)width;
        destination[7] = height == 256 ? (byte)0 : (byte)height;
        destination[8] = 0;
        destination[9] = 0;
        BinaryPrimitives.WriteUInt16LittleEndian(destination[10..], isCursor ? (ushort)hotspotX : (ushort)1);
        BinaryPrimitives.WriteUInt16LittleEndian(destination[12..], isCursor ? (ushort)hotspotY : (ushort)32);
        BinaryPrimitives.WriteInt32LittleEndian(destination[14..], pngPayload.Length);
        BinaryPrimitives.WriteInt32LittleEndian(destination[18..], ContainerOverhead);
        pngPayload.CopyTo(destination[ContainerOverhead..]);

        bytesWrittenOrRequired = required;
        error = EncodeError.None;
        return true;
    }
}
