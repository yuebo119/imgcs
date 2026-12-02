// WebP 编解码入口：容器解析 → VP8 有损解码 / VP8L 无损解码，ALPH 透明通道合成；编码输出 VP8L。
using System.Runtime.InteropServices;
using ImgCs.Codecs.Webp.Vp8;
using ImgCs.Core;
using ImgCs.Core.Pixels;

namespace ImgCs.Codecs.Webp;

internal static class WebpCodec
{
    public static bool TryDecode(in DecodeRequest request, out DecodeResult result)
    {
        var data = request.Input;
        if (!WebpContainer.TryParse(data, out var file, out var error))
        {
            result = DecodeResult.Failure(error);
            return false;
        }

        ImageInfo info;
        if (file.HasLossless)
        {
            var payload = data.Slice(file.LosslessOffset, file.LosslessLength);
            if (!TryReadLosslessInfo(payload, out var width, out var height, out var hasAlpha))
            {
                result = DecodeResult.Failure(DecodeError.InvalidData);
                return false;
            }

            info = new ImageInfo(ImageFormat.Webp, width, height, 8, hasAlpha, isInterlaced: false);
            if (!request.TryPrepare(info, out var destination, out var allocatedLossless, out error))
            {
                result = DecodeResult.Failure(error);
                return false;
            }

            if (request.Mode == DecodeMode.InfoOnly)
            {
                result = new DecodeResult(info, DecodeError.None, allocatedLossless);
                return true;
            }

            if (!Vp8lDecoder.TryDecodeInto(payload, destination.Pixels, destination.Stride, out width, out height))
            {
                error = Vp8lDecoder.Error == Vp8lDecoder.Vp8lDecodeError.DestinationTooSmall
                    ? DecodeError.DestinationTooSmall
                    : DecodeError.InvalidData;
                result = DecodeResult.Failure(error);
                return false;
            }

            result = new DecodeResult(info, DecodeError.None, allocatedLossless);
            return true;
        }

        if (file.LossyLength == 0)
        {
            result = DecodeResult.Failure(DecodeError.InvalidData);
            return false;
        }

        var lossyPayload = data.Slice(file.LossyOffset, file.LossyLength);
        if (!Vp8Decoder.TryReadSize(lossyPayload, out var lossyWidth, out var lossyHeight))
        {
            result = DecodeResult.Failure(DecodeError.InvalidData);
            return false;
        }

        info = new ImageInfo(ImageFormat.Webp, lossyWidth, lossyHeight, 8, file.AlphaLength > 0, isInterlaced: false);
        if (!request.TryPrepare(info, out var lossyDestination, out var allocatedRgba, out error))
        {
            result = DecodeResult.Failure(error);
            return false;
        }

        if (request.Mode == DecodeMode.InfoOnly)
        {
            result = new DecodeResult(info, DecodeError.None, allocatedRgba);
            return true;
        }

        if (!Vp8Decoder.TryDecode(lossyPayload, lossyDestination.Pixels, lossyDestination.Stride, out lossyWidth, out lossyHeight, out error))
        {
            result = DecodeResult.Failure(error);
            return false;
        }

        if (file.AlphaLength > 0 &&
            !TryApplyAlpha(data.Slice(file.AlphaOffset, file.AlphaLength), lossyDestination.Pixels, lossyDestination.Stride, lossyWidth, lossyHeight))
        {
            result = DecodeResult.Failure(DecodeError.InvalidData);
            return false;
        }

        result = new DecodeResult(info, DecodeError.None, allocatedRgba);
        return true;
    }

    private static bool TryReadLosslessInfo(ReadOnlySpan<byte> payload, out int width, out int height, out bool hasAlpha)
    {
        width = 0;
        height = 0;
        hasAlpha = false;
        if (payload.Length < 5) return false;

        var reader = new Vp8lBitReader(payload);
        if (reader.ReadBits(8) != 0x2F) return false;
        width = reader.ReadBits(14) + 1;
        height = reader.ReadBits(14) + 1;
        hasAlpha = reader.ReadBits(1) != 0;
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

        // filter ≠ 0 时反滤波要就地改写，整帧 alpha 缓冲不能省；请求视图固定为 pixelCount，
        // 避免把池块的实际容量误当成有效像素长度。
        var alphaBuffer = ImgCs.Primitives.Memory.BufferPool.Rent(pixelCount, out var alpha);
        try
        {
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
            ImgCs.Primitives.Memory.BufferPool.Return(alphaBuffer);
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

    public static bool TryEncode(in EncodeRequest<EmptyEncodeConfig> request, out EncodeResult result)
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

    private static bool EncodeCore(in EncodeRequest<EmptyEncodeConfig> request, out int bytesWritten, out EncodeError error)
    {
        bytesWritten = 0;
        error = EncodeError.None;
        var rgba = request.Source.Pixels;
        var width = request.Source.Width;
        var height = request.Source.Height;
        var stride = request.Source.Stride;
        var destination = request.Destination;

        var bound = GetMaxEncodedSize(width, height);
        var rented = ImgCs.Primitives.Memory.BufferPool.Rent(bound);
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
            ImgCs.Primitives.Memory.BufferPool.Return(rented);
        }
    }

    public static bool TryEncodeLossy(in EncodeRequest<WebpLossyEncodeOptions> request, out EncodeResult result)
    {
        if (!request.TryPrepare(out var error))
        {
            result = EncodeResult.Failure(error);
            return false;
        }

        var rgba = request.Source.Pixels;
        var width = request.Source.Width;
        var height = request.Source.Height;
        var stride = request.Source.Stride;
        var destination = request.Destination;

        var bound = GetMaxEncodedSize(width, height);
        var rented = ImgCs.Primitives.Memory.BufferPool.Rent(bound);
        try
        {
            if (!Vp8Encoder.TryEncode(rgba, width, height, stride, request.Options.Quality, rented, out var payloadLength, out error))
            {
                result = new EncodeResult(payloadLength, error);
                return false;
            }

            var riffSize = 4 + 8 + payloadLength + (payloadLength & 1);
            var total = 8 + riffSize;
            if (destination.Length < total)
            {
                result = new EncodeResult(total, EncodeError.BufferTooSmall);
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
            destination[15] = (byte)' ';
            WriteInt32(destination, 16, payloadLength);
            rented.AsSpan(0, payloadLength).CopyTo(destination[20..]);
            if ((payloadLength & 1) != 0) destination[20 + payloadLength] = 0;

            result = new EncodeResult(total, EncodeError.None);
            return true;
        }
        finally
        {
            ImgCs.Primitives.Memory.BufferPool.Return(rented);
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
