// WebP 编解码入口：容器解析 → VP8 有损解码 / VP8L 无损解码，ALPH 透明通道合成；编码输出 VP8L。
using System.Runtime.InteropServices;
using ImgCs.Codecs.Webp.Vp8;
using ImgCs.Core.Pixels;

namespace ImgCs.Codecs.Webp;

internal static class WebpCodec
{
    public static bool TryReadInfo(ReadOnlySpan<byte> data, out ImageInfo info, out DecodeError error)
    {
        info = default;
        if (!WebpContainer.TryParse(data, out var file, out error)) return false;

        if (file.HasLossless)
        {
            var reader = new Vp8lBitReader(data.Slice(file.LosslessOffset, file.LosslessLength));
            if (reader.ReadBits(8) != 0x2F) { error = DecodeError.InvalidData; return false; }
            var width = reader.ReadBits(14) + 1;
            var height = reader.ReadBits(14) + 1;
            if (!ImageLimits.IsValid(width, height)) { error = DecodeError.DimensionTooLarge; return false; }
            info = new ImageInfo(ImageFormat.Webp, width, height, 8, hasAlpha: true, isInterlaced: false);
            return true;
        }

        if (file.LossyLength == 0)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        if (!Vp8Decoder.TryReadSize(data.Slice(file.LossyOffset, file.LossyLength), out var lossyWidth, out var lossyHeight))
        {
            error = DecodeError.InvalidData;
            return false;
        }

        if (!ImageLimits.IsValid(lossyWidth, lossyHeight))
        {
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        info = new ImageInfo(ImageFormat.Webp, lossyWidth, lossyHeight, 8, file.AlphaLength > 0, isInterlaced: false);
        return true;
    }

    public static bool TryDecodeInto(ReadOnlySpan<byte> data, Span<byte> destination, int stride, out ImageInfo info, out DecodeError error)
    {
        info = default;
        if (!WebpContainer.TryParse(data, out var file, out error)) return false;

        if (file.HasLossless)
        {
            // 解码器内部用池化整帧缓冲，并把 RGBA 打包 uint 直接置换写成目标 BGRA 字节序，
            // 因此这里不再新建中间像素数组。容器层只记块的偏移与长度，载荷不复制。
            var payload = data.Slice(file.LosslessOffset, file.LosslessLength);
            if (!Vp8lDecoder.TryDecodeInto(payload, destination, stride, out var width, out var height))
            {
                error = Vp8lDecoder.FailReason.StartsWith("destination", StringComparison.Ordinal)
                    || Vp8lDecoder.FailReason == "stride"
                    ? DecodeError.DestinationTooSmall
                    : DecodeError.InvalidData;
                return false;
            }

            info = new ImageInfo(ImageFormat.Webp, width, height, 8, hasAlpha: true, isInterlaced: false);
            return true;
        }

        if (file.LossyLength == 0)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        if (!Vp8Decoder.TryDecode(data.Slice(file.LossyOffset, file.LossyLength), destination, stride, out var lossyWidth, out var lossyHeight, out error))
        {
            return false;
        }

        if (file.AlphaLength > 0)
        {
            if (!TryApplyAlpha(data.Slice(file.AlphaOffset, file.AlphaLength), destination, stride, lossyWidth, lossyHeight))
            {
                error = DecodeError.InvalidData;
                return false;
            }
        }

        info = new ImageInfo(ImageFormat.Webp, lossyWidth, lossyHeight, 8, file.AlphaLength > 0, isInterlaced: false);
        return true;
    }

    /// <summary>ALPH 块：1 字节头（压缩方式 2 位、过滤方式 2 位、预处理 2 位）+ 位流。</summary>
    private static bool TryApplyAlpha(ReadOnlySpan<byte> payload, Span<byte> destination, int stride, int width, int height)
    {
        if (payload.Length < 1) return false;
        var header = payload[0];
        var compression = header & 3;
        var filter = (header >> 2) & 3;
        var bitstream = payload[1..];
        var pixelCount = width * height;

        // filter ≠ 0 时反滤波要就地改写，整帧 alpha 缓冲不能省；但它原为每次 new / ToArray 的
        // 2 MB 大对象，改走池。显式取 pixelCount 长度（池块的 Length 大于请求值）
        var alphaBuffer = ImgCs.Core.Memory.BufferPool.Rent(pixelCount);
        try
        {
            var alpha = alphaBuffer.AsSpan(0, pixelCount);
            if (compression == 0)
            {
                if (bitstream.Length < pixelCount) return false;
                bitstream[..pixelCount].CopyTo(alpha);
            }
            else if (compression == 1)
            {
                if (!Vp8lDecoder.TryDecodeAlpha(bitstream, width, height, alpha)) return false;
            }
            else
            {
                return false;
            }

            if (filter != 0 && !UnfilterAlpha(alpha, width, height, filter)) return false;

            for (var y = 0; y < height; y++)
            {
                var row = destination.Slice(y * stride, width * 4);
                var sourceRow = alpha.Slice(y * width, width);
                for (var x = 0; x < width; x++) row[x * 4 + 3] = sourceRow[x];
            }

            return true;
        }
        finally
        {
            ImgCs.Core.Memory.BufferPool.Return(alphaBuffer);
        }
    }

    private static bool UnfilterAlpha(Span<byte> alpha, int width, int height, int filter)
    {
        if (filter is < 1 or > 3) return false;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var index = y * width + x;
                int predictor;
                if (x == 0 && y == 0)
                {
                    predictor = 0;
                }
                else if (x == 0)
                {
                    predictor = alpha[index - width];
                }
                else if (y == 0)
                {
                    predictor = alpha[index - 1];
                }
                else
                {
                    predictor = filter switch
                    {
                        1 => alpha[index - 1],
                        2 => alpha[index - width],
                        _ => Math.Clamp(alpha[index - 1] + alpha[index - width] - alpha[index - width - 1], 0, 255),
                    };
                }

                alpha[index] = (byte)((predictor + alpha[index]) & 0xFF);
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
