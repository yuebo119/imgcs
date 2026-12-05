// WebP 编解码入口：容器解析 → VP8 有损解码 / VP8L 无损解码，ALPH 透明通道合成；编码输出 VP8L。
using System.Runtime.InteropServices;
using ImgCs.Codecs.Webp.Vp8;
using ImgCs.Core;
using ImgCs.Core.Pixels;
using ImgCs.Primitives.Memory;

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
        using var alphaOwner = new PooledBuffer(pixelCount);
        var alpha = alphaOwner.View;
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

        // T-F07：容器层上界（width×height×8 + 1 KB）超过共享池 16 MB 档，改局部池复用。
        var bound = GetMaxEncodedSize(width, height);
        var rentedBuffer = Vp8lEncoder.RentLarge(bound);
        var rented = rentedBuffer.AsSpan(0, bound);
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
                error = EncodeError.DestinationTooSmall;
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
            rented[..payloadLength].CopyTo(destination[20..]);
            if ((payloadLength & 1) != 0) destination[20 + payloadLength] = 0;

            bytesWritten = total;
            return true;
        }
        finally
        {
            Vp8lEncoder.LargePool.Return(rentedBuffer);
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
        using var rentedOwner = new PooledBuffer(bound);
        var rented = rentedOwner.View;
        if (!Vp8Encoder.TryEncode(rgba, width, height, stride, request.Options.Quality, rented, out var payloadLength, out error))
        {
            result = new EncodeResult(payloadLength, error);
            return false;
        }

        // 透明像素存在时按容器规范补 VP8X + ALPH：alpha 走无损子流（VP8L 的绿色通道），
        // 全不透明时不写，产物与原行为逐字节一致。解码侧由 Vp8lDecoder.TryDecodeAlpha 对接。
        // 不做「低比例透明就丢弃」的取舍：ADR-026 明确不允许用体积换 PSNR 越线，
        // 而丢掉 12% 的随机 alpha 会让该语料的 PSNR 差从 −0.01 掉到 −4.85 dB。
        var hasAlpha = false;
        for (var row = 0; row < height && !hasAlpha; row++)
        {
            var rowStart = row * stride;
            for (var x = 3; x < width * 4; x += 4)
            {
                if (rgba[rowStart + x] != 255)
                {
                    hasAlpha = true;
                    break;
                }
            }
        }

        var alphaLength = 0;
        using var alphaSourceOwner = hasAlpha ? new PooledBuffer(width * height * 4) : default;
        using var alphaEncodedOwner = hasAlpha ? new PooledBuffer(bound) : default;
        if (hasAlpha)
        {
            var alphaSource = alphaSourceOwner.View;
            for (var row = 0; row < height; row++)
            {
                var sourceRow = row * stride;
                var targetRow = row * width * 4;
                for (var x = 0; x < width; x++)
                {
                    var s = sourceRow + (x * 4);
                    var t = targetRow + (x * 4);
                    alphaSource[t] = 0;
                    alphaSource[t + 1] = rgba[s + 3];
                    alphaSource[t + 2] = 0;
                    alphaSource[t + 3] = 255;
                }
            }

            var alphaEncoded = alphaEncodedOwner.View;
            if (!Vp8lEncoder.TryEncode(alphaSource, width, height, width * 4, alphaEncoded, out var encodedLength, out error)
                || encodedLength <= 5)
            {
                result = new EncodeResult(encodedLength, error == EncodeError.None ? EncodeError.InvalidArgument : error);
                return false;
            }

            // 去掉 VP8L 头（签名 8 + 宽 14 + 高 14 + alpha 标志 1 + 版本 3 = 40 位 = 5 字节），
            // ALPH 子流从变换位开始。
            alphaLength = encodedLength - 5;
        }

        // 有 ALPH 时 VP8 chunk 的数据长度向上取偶：帧数据按内部 frame tag 的长度读取，尾部多出的 0
        // 被忽略；而对照解码器在多 chunk 容器里按 chunk size 推进，不会跳过最后一个 chunk 的尾部 padding。
        // 无 alpha 的单 chunk 产物保持原行为，逐字节不变。
        var vp8ChunkSize = hasAlpha ? payloadLength + (payloadLength & 1) : payloadLength;
        var vp8xSize = hasAlpha ? 18 : 0;
        var alphSize = hasAlpha ? 8 + 1 + alphaLength + ((1 + alphaLength) & 1) : 0;
        var vp8Size = 8 + vp8ChunkSize;
        var riffSize = 4 + vp8xSize + alphSize + vp8Size;
        var total = 8 + riffSize;
        if (destination.Length < total)
        {
            result = new EncodeResult(total, EncodeError.DestinationTooSmall);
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

        var offset = 12;
        if (hasAlpha)
        {
            destination[offset] = (byte)'V';
            destination[offset + 1] = (byte)'P';
            destination[offset + 2] = (byte)'8';
            destination[offset + 3] = (byte)'X';
            WriteInt32(destination, offset + 4, 10);
            destination[offset + 8] = 0x10; // flags：bit 4 = alpha
            destination[offset + 9] = 0;
            destination[offset + 10] = 0;
            destination[offset + 11] = 0;
            var canvasWidth = width - 1;
            destination[offset + 12] = (byte)canvasWidth;
            destination[offset + 13] = (byte)(canvasWidth >> 8);
            destination[offset + 14] = (byte)(canvasWidth >> 16);
            var canvasHeight = height - 1;
            destination[offset + 15] = (byte)canvasHeight;
            destination[offset + 16] = (byte)(canvasHeight >> 8);
            destination[offset + 17] = (byte)(canvasHeight >> 16);
            offset += 18;

            destination[offset] = (byte)'A';
            destination[offset + 1] = (byte)'L';
            destination[offset + 2] = (byte)'P';
            destination[offset + 3] = (byte)'H';
            WriteInt32(destination, offset + 4, 1 + alphaLength);
            destination[offset + 8] = 0x01; // compression = 1（VP8L），无预处理、无滤波
            alphaEncodedOwner.View.Slice(5, alphaLength).CopyTo(destination[(offset + 9)..]);
            offset += 8 + 1 + alphaLength;
            if (((1 + alphaLength) & 1) != 0)
            {
                destination[offset] = 0;
                offset++;
            }
        }

        destination[offset] = (byte)'V';
        destination[offset + 1] = (byte)'P';
        destination[offset + 2] = (byte)'8';
        destination[offset + 3] = (byte)' ';
        WriteInt32(destination, offset + 4, vp8ChunkSize);
        rented[..payloadLength].CopyTo(destination[(offset + 8)..]);
        if ((payloadLength & 1) != 0)
        {
            destination[offset + 8 + payloadLength] = 0;
        }

        offset += 8 + vp8ChunkSize;

        result = new EncodeResult(total, EncodeError.None);
        return true;
    }

    private static void WriteInt32(Span<byte> data, int offset, int value)
    {
        data[offset] = (byte)value;
        data[offset + 1] = (byte)(value >> 8);
        data[offset + 2] = (byte)(value >> 16);
        data[offset + 3] = (byte)(value >> 24);
    }
}
