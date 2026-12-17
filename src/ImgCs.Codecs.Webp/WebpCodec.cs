// WebP 编解码入口：容器解析 → VP8 有损解码 / VP8L 无损解码，ALPH 透明通道合成；编码输出 VP8L。
using System.Runtime.InteropServices;
using ImgCs.Codecs.Webp.Vp8;
using ImgCs.Core;
using ImgCs.Core.Pixels;
using ImgCs.Primitives.Memory;

namespace ImgCs.Codecs.Webp;

internal static partial class WebpCodec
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
        // 动画容器（RIFF + VP8X + ANIM/ANMF）没有顶层 VP8/VP8L，画布信息在 VP8X 里（ADR-032 §3）。
        // InfoOnly 直接返回画布尺寸与 alpha 标志；像素入口在下面按能力边界返回 UnsupportedFeature。
        if (request.Mode == DecodeMode.InfoOnly && file.HasVp8x)
        {
            info = new ImageInfo(
                ImageFormat.Webp,
                file.CanvasWidth,
                file.CanvasHeight,
                bitsPerChannel: 8,
                hasAlpha: file.HasAlphaFlag || file.AlphaLength > 0,
                isInterlaced: false,
                orientation: (byte)WebpMetadata.ReadOrientation(data),
                hasIccProfile: WebpMetadata.HasIccProfile(data), // TP13-b codec 自填
                isGrayscale: false,
                isLossless: file.HasLossless,
                frameCount: file.FrameCount > 1 ? file.FrameCount : 1);
            if (!request.TryPrepare(info, out _, out var allocatedCanvas, out error))
            {
                result = DecodeResult.Failure(error);
                return false;
            }

            result = new DecodeResult(info, DecodeError.None, allocatedCanvas);
            return true;
        }

        if (file.HasLossless)
        {
            var payload = data.Slice(file.LosslessOffset, file.LosslessLength);
            if (!TryReadLosslessInfo(payload, out var width, out var height, out var hasAlpha))
            {
                result = DecodeResult.Failure(DecodeError.InvalidData);
                return false;
            }

            info = new ImageInfo(ImageFormat.Webp, width, height, 8, hasAlpha || file.HasAlphaFlag, isInterlaced: false,
                orientation: (byte)WebpMetadata.ReadOrientation(data), hasIccProfile: WebpMetadata.HasIccProfile(data), isGrayscale: false, isLossless: true, frameCount: file.FrameCount > 1 ? file.FrameCount : 1); // TP13-b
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
            // 合法动画容器但本入口不解帧：能力边界，不是数据损坏（ADR-032 / FR-10）。
            error = file.IsAnimationContainer ? DecodeError.UnsupportedFeature : DecodeError.InvalidData;
            result = DecodeResult.Failure(error);
            return false;
        }

        var lossyPayload = data.Slice(file.LossyOffset, file.LossyLength);
        if (!Vp8Decoder.TryReadSize(lossyPayload, out var lossyWidth, out var lossyHeight))
        {
            result = DecodeResult.Failure(DecodeError.InvalidData);
            return false;
        }

        info = new ImageInfo(ImageFormat.Webp, lossyWidth, lossyHeight, 8, file.AlphaLength > 0 || file.HasAlphaFlag, isInterlaced: false,
            orientation: (byte)WebpMetadata.ReadOrientation(data), hasIccProfile: WebpMetadata.HasIccProfile(data), isGrayscale: false, isLossless: false, frameCount: file.FrameCount > 1 ? file.FrameCount : 1); // TP13-b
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

    internal static bool TryReadLosslessInfo(ReadOnlySpan<byte> payload, out int width, out int height, out bool hasAlpha)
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

    // 审计加固（2026-12-14）：width*height*8 在 16384² 时达 2^31 回绕为负；long 计算后夹上界。
    public static int GetMaxEncodedSize(int width, int height) =>
        (int)Math.Min(int.MaxValue, 12L + 8 + 64 + (long)width * height * 8 + 1024);

    public static bool TryEncode(in EncodeRequest<EmptyEncodeConfig> request, out EncodeResult result)
    {
        if (!request.TryPrepare(out var error))
        {
            result = EncodeResult.Failure(error);
            return false;
        }

        var encoded = EncodeCore(request.Source.Pixels, request.Source.Width, request.Source.Height, request.Source.Stride, request.Destination, ImageMetadata.Empty, WebpLosslessEffort.Default, out var bytesWritten, out error, out var warnings);
        result = new EncodeResult(bytesWritten, error, warnings);
        return encoded;
    }

    /// <summary>WebP 无损编码（ADR-035，IR-18）：接受 effort 与元数据选项。</summary>
    public static bool TryEncodeLossless(in EncodeRequest<WebpLosslessEncodeOptions> request, out EncodeResult result)
    {
        if (!request.TryPrepare(out var error))
        {
            result = EncodeResult.Failure(error);
            return false;
        }

        var metadata = MetadataWriter.ApplyPolicy(request.Options.Metadata, request.Options.MetadataPolicy, out var policyWarnings);
        var encoded = EncodeCore(request.Source.Pixels, request.Source.Width, request.Source.Height, request.Source.Stride, request.Destination, metadata, request.Options.Effort, out var bytesWritten, out error, out var warnings);
        result = new EncodeResult(bytesWritten, error, policyWarnings | warnings);
        return encoded;
    }

    private static bool EncodeCore(ReadOnlySpan<byte> rgba, int width, int height, int stride, Span<byte> destination, ImageMetadata metadata, WebpLosslessEffort effort, out int bytesWritten, out EncodeError error, out EncodeWarning warnings)
    {
        bytesWritten = 0;
        error = EncodeError.None;
        warnings = EncodeWarning.None;

        // T-F07：容器层上界（width×height×8 + 1 KB）超过共享池 16 MB 档，改局部池复用。
        var bound = GetMaxEncodedSize(width, height);
        var rentedBuffer = Vp8lEncoder.RentLarge(bound);
        var rented = rentedBuffer.AsSpan(0, bound);
        try
        {
            if (!Vp8lEncoder.TryEncode(rgba, width, height, stride, rented, out var payloadLength, out error, effort))
            {
                // S-9：回填容器总长（RIFF 头 12 + chunk 头 8 + payload + 偶数字节填充），
                // 不是 VP8L 载荷长度，否则按回填值扩容后仍会缺 20 字节。
                bytesWritten = 20 + payloadLength + (payloadLength & 1);
                return false;
            }

            // 元数据（ADR-035，IR-02）：有任一可写块时容器升级为 VP8X，块序在 VP8L 之前。
            var hasMetadata = WebpMetadataWriter.HasAny(metadata);
            var vp8xSize = hasMetadata ? 18 : 0;
            var metaSize = (int)WebpMetadataWriter.GetChunkBytes(metadata);
            var riffSize = 4 + vp8xSize + metaSize + 8 + payloadLength + (payloadLength & 1);
            var total = 8 + riffSize;
            if (!EncodeDestinationGuard.Ensure(destination, total, out bytesWritten, out error)) return false;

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
            if (hasMetadata)
            {
                offset = WebpMetadataWriter.WriteVp8x(destination, offset, WebpMetadataWriter.Flags(metadata, hasAlpha: false, hasAnimation: false), width, height);
                offset = WebpMetadataWriter.WriteChunks(destination, offset, metadata, out var writeWarnings);
                warnings |= writeWarnings;
            }

            destination[offset] = (byte)'V';
            destination[offset + 1] = (byte)'P';
            destination[offset + 2] = (byte)'8';
            destination[offset + 3] = (byte)'L';
            WriteInt32(destination, offset + 4, payloadLength);
            rented[..payloadLength].CopyTo(destination[(offset + 8)..]);
            if ((payloadLength & 1) != 0) destination[offset + 8 + payloadLength] = 0;

            bytesWritten = total;
            return true;
        }
        finally
        {
            Vp8lEncoder.ReturnLarge(rentedBuffer);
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

        // RIFF 块长度必须是偶数：VP8 载荷为奇数时补 1 字节 0 并把补位计入 chunk size 与 RIFF size。
        // 旧实现只在有 ALPH 时补齐；无 alpha 的奇数载荷缺补位，严格解码器拒绝解码（2026-12-07 修复）。
        // 元数据（ADR-035，IR-02）：有任一可写块时容器升级为 VP8X，块序 ICCP、EXIF、XMP 在图像数据之前。
        var metadata = MetadataWriter.ApplyPolicy(request.Options.Metadata, request.Options.MetadataPolicy, out var warnings);
        var hasMetadata = WebpMetadataWriter.HasAny(metadata);
        var hasVp8x = hasAlpha || hasMetadata;
        var vp8ChunkSize = payloadLength + (payloadLength & 1);
        var vp8xSize = hasVp8x ? 18 : 0;
        var metaSize = (int)WebpMetadataWriter.GetChunkBytes(metadata);
        var alphSize = hasAlpha ? 8 + 1 + alphaLength + ((1 + alphaLength) & 1) : 0;
        var vp8Size = 8 + vp8ChunkSize;
        var riffSize = 4 + vp8xSize + metaSize + alphSize + vp8Size;
        var total = 8 + riffSize;
        // B-5 例外：本函数直接构造 EncodeResult（无边写变量形态），判据与回填与 EncodeDestinationGuard 一致。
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
        if (hasVp8x)
        {
            offset = WebpMetadataWriter.WriteVp8x(destination, offset, WebpMetadataWriter.Flags(metadata, hasAlpha, hasAnimation: false), width, height);
        }

        if (hasMetadata)
        {
            offset = WebpMetadataWriter.WriteChunks(destination, offset, metadata, out var writeWarnings);
            warnings |= writeWarnings;
        }

        if (hasAlpha)
        {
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

        result = new EncodeResult(total, EncodeError.None, warnings);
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
