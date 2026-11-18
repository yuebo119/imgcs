// WebP 编解码入口：容器解析 → VP8L 无损（首版）；VP8 有损解码与 VP8L 编码见后续任务。
namespace ImgCs.Codecs.Webp;

internal static class WebpCodec
{
    public static bool TryReadInfo(ReadOnlySpan<byte> data, out ImageInfo info, out DecodeError error)
    {
        info = default;
        if (!WebpContainer.TryParse(data, [], out var file, out error)) return false;

        if (file.HasLossless)
        {
            var reader = new Vp8lBitReader(file.LosslessPayload.Span);
            if (reader.ReadBits(8) != 0x2F) { error = DecodeError.InvalidData; return false; }
            var width = reader.ReadBits(14) + 1;
            var height = reader.ReadBits(14) + 1;
            if (!ImageLimits.IsValid(width, height)) { error = DecodeError.DimensionTooLarge; return false; }
            info = new ImageInfo(ImageFormat.Webp, width, height, 8, hasAlpha: true, isInterlaced: false);
            return true;
        }

        error = DecodeError.UnsupportedFeature; // VP8 有损解码尚未接入
        return false;
    }

    public static bool TryDecodeInto(ReadOnlySpan<byte> data, Span<byte> destination, int stride, out ImageInfo info, out DecodeError error)
    {
        info = default;
        if (!WebpContainer.TryParse(data, [], out var file, out error)) return false;

        if (!file.HasLossless)
        {
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        var payload = file.LosslessPayload.Span;
        if (!Vp8lDecoder.TryDecode(payload, out var width, out var height, out var pixels))
        {
            error = DecodeError.InvalidData;
            return false;
        }

        info = new ImageInfo(ImageFormat.Webp, width, height, 8, hasAlpha: true, isInterlaced: false);

        var required = (long)stride * (height - 1) + width * 4L;
        if (stride < width * 4 || destination.Length < required)
        {
            error = DecodeError.DestinationTooSmall;
            return false;
        }

        for (var y = 0; y < height; y++)
        {
            var row = destination.Slice(y * stride, width * 4);
            for (var x = 0; x < width; x++)
            {
                var argb = pixels[y * width + x];
                row[x * 4] = (byte)(argb >> 16);
                row[x * 4 + 1] = (byte)(argb >> 8);
                row[x * 4 + 2] = (byte)argb;
                row[x * 4 + 3] = (byte)(argb >> 24);
            }
        }

        return true;
    }

    public static int GetMaxEncodedSize(int width, int height) => 12 + 8 + 64 + width * height * 8 + 1024;

    public static bool TryEncode(ReadOnlySpan<byte> rgba, int width, int height, int stride, WebpEncodeOptions options, Span<byte> destination, out int bytesWritten, out EncodeError error)
    {
        bytesWritten = 0;
        error = EncodeError.None;
        _ = options;

        var bound = GetMaxEncodedSize(width, height);
        var rented = ImgCs.Core.Memory.BufferPool.Rent(bound);
        try
        {
            if (!Vp8lEncoder.TryEncode(rgba, width, height, stride, rented, out var payloadLength, out error))
            {
                bytesWritten = payloadLength;
                return false;
            }

            var riffSize = 4 + 8 + payloadLength + (payloadLength & 1);
            var total = 8 + riffSize;
            if (destination.Length < total)
            {
                bytesWritten = total;
                error = EncodeError.BufferTooSmall;
                return false;
            }

            destination[0] = (byte)'R';
            destination[1] = (byte)'I';
            destination[2] = (byte)'F';
            destination[3] = (byte)'F';
            WriteInt32(destination, 4, riffSize);
            destination[8] = (byte)'W';
            destination[9] = (byte)'E';
            destination[10] = (byte)'B';
            destination[11] = (byte)'P';
            destination[12] = (byte)'V';
            destination[13] = (byte)'P';
            destination[14] = (byte)'8';
            destination[15] = (byte)'L';
            WriteInt32(destination, 16, payloadLength);
            rented.AsSpan(0, payloadLength).CopyTo(destination[20..]);
            if ((payloadLength & 1) != 0) destination[20 + payloadLength] = 0;

            bytesWritten = total;
            return true;
        }
        finally
        {
            ImgCs.Core.Memory.BufferPool.Return(rented);
        }
    }

    private static void WriteInt32(Span<byte> data, int offset, int value)
    {
        data[offset] = (byte)value;
        data[offset + 1] = (byte)(value >> 8);
        data[offset + 2] = (byte)(value >> 16);
        data[offset + 3] = (byte)(value >> 24);
    }
}
