using System.Buffers.Binary;

namespace ImgCs.Codecs.Icon;

/// <summary>ICO/CUR 容器写出。条目载荷由调用方（门面）用 PNG 编码器生成。</summary>
internal static class IconEncoder
{
    public const int ContainerOverhead = 22;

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
            error = EncodeError.BufferTooSmall;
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
