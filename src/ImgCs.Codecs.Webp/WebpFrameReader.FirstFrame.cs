// WebP 动画首帧快路径（ADR-036）：只解析并合成首个 ANMF，不解码也不校验后续帧。
using ImgCs.Core;
using ImgCs.Primitives.Memory;

namespace ImgCs.Codecs.Webp;

internal static partial class WebpFrameReader
{
    /// <summary>
    /// 动画 WebP 首帧（ADR-036）：只解析并合成首个 ANMF，不解码也不校验后续帧。
    /// 非动画容器返回 UnsupportedFeature，由门面退回静态解码。
    /// </summary>
    public static bool TryDecodeFirstFrame(
        ReadOnlySpan<byte> data,
        in DecodeOptions options,
        out byte[] pixels,
        out ImageInfo info,
        out DecodeError error)
    {
        pixels = [];
        info = default;
        error = DecodeError.UnsupportedFeature;

        if (data.Length < 12 || !data[..4].SequenceEqual("RIFF"u8) || !data.Slice(8, 4).SequenceEqual("WEBP"u8))
        {
            error = DecodeError.InvalidSignature;
            return false;
        }

        if (!WebpContainer.TryParse(data, out var file, out error)) return false;
        if (!file.IsAnimationContainer)
        {
            error = DecodeError.UnsupportedFeature;
            return false;
        }
        if (!file.HasAnim || file.FrameCount <= 0)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        var canvasWidth = file.CanvasWidth;
        var canvasHeight = file.CanvasHeight;
        if (canvasWidth <= 0 || canvasHeight <= 0)
        {
            error = DecodeError.InvalidData;
            return false;
        }
        if (!ImageSizeLimits.IsValidAboveDefault(canvasWidth, canvasHeight) || !options.IsValid(canvasWidth, canvasHeight))
        {
            error = DecodeError.DimensionTooLarge;
            return false;
        }
        if (options.MaxWorkingSetBytes > 0 && (long)canvasWidth * canvasHeight * 4 > options.MaxWorkingSetBytes)
        {
            error = DecodeError.DimensionTooLarge;
            return false;
        }
        if (options.CancellationToken.IsCancellationRequested)
        {
            error = DecodeError.Cancelled;
            return false;
        }

        // 只扫到首个 ANMF：后续帧不解码也不校验（首帧语义）。
        var span = data;
        var riffEnd = Math.Min(span.Length, (long)ReadUInt32(span, 4) + 8);
        var position = 12;
        while (position + 8 <= riffEnd)
        {
            var fourCc = span.Slice(position, 4);
            var chunkSize = ReadUInt32(span, position + 4);
            var payloadStart = position + 8;
            if (payloadStart + (long)chunkSize > riffEnd) break;

            if (fourCc.SequenceEqual(Anf))
            {
                if (chunkSize < 16)
                {
                    error = DecodeError.InvalidData;
                    return false;
                }

                var canvas = new byte[canvasWidth * canvasHeight * 4];
                if (!TryCompositeAnmf(
                        data, canvas, canvasWidth, canvasHeight,
                        payloadStart, (int)chunkSize,
                        out _, out _, out _, out _, out _, out _, out error))
                {
                    return false;
                }

                pixels = canvas;
                // 与 WebpCodec 的 VP8X 动画容器 InfoOnly 口径一致（画布尺寸、alpha 标志、帧数、方向、ICC）。
                info = new ImageInfo(ImageFormat.Webp, canvasWidth, canvasHeight, 8, file.HasAlphaFlag || file.AlphaLength > 0, isInterlaced: false,
                    orientation: (byte)WebpMetadata.ReadOrientation(data), hasIccProfile: WebpMetadata.HasIccProfile(data), isGrayscale: false, isLossless: file.HasLossless, frameCount: file.FrameCount > 1 ? file.FrameCount : 1);
                error = DecodeError.None;
                return true;
            }

            position = (int)(payloadStart + chunkSize + (chunkSize & 1));
        }

        error = DecodeError.InvalidData;
        return false;
    }

    /// <summary>
    /// ANMF 载荷（20 字节头 + 子块）：
    /// X(3) Y(3) W-1(3) H-1(3) duration(3) flags(1)，随后是 ALPH / VP8 / VP8L 子块。
    /// X/Y 以 2 像素为单位。把一帧合成到画布，不添加帧也不处理 dispose。
    /// </summary>
    private static bool TryCompositeAnmf(
        ReadOnlySpan<byte> data,
        byte[] canvas,
        int canvasWidth,
        int canvasHeight,
        int payloadStart,
        int payloadLength,
        out int durationMs,
        out int left,
        out int top,
        out int frameWidth,
        out int frameHeight,
        out bool disposeToBackground,
        out DecodeError error)
    {
        error = DecodeError.None;
        durationMs = 0;
        left = 0;
        top = 0;
        frameWidth = 0;
        frameHeight = 0;
        disposeToBackground = false;
        var span = data;

        left = (int)ReadUInt24(span, payloadStart) * 2;
        top = (int)ReadUInt24(span, payloadStart + 3) * 2;
        frameWidth = (int)ReadUInt24(span, payloadStart + 6) + 1;
        frameHeight = (int)ReadUInt24(span, payloadStart + 9) + 1;
        durationMs = (int)ReadUInt24(span, payloadStart + 12);
        var flags = span[payloadStart + 15];
        var blend = (flags & 0x02) == 0;      // 0 表示与画布混合
        disposeToBackground = (flags & 0x01) != 0;

        if (frameWidth <= 0 || frameHeight <= 0) { error = DecodeError.InvalidData; return false; }
        if (!ImageSizeLimits.IsValidAboveDefault(frameWidth, frameHeight))
        {
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        // 把该帧的 ALPH / VP8 / VP8L 子块重新包成一个最小 RIFF，交给静态解码器。
        if (!TryBuildFrameRiff(span, payloadStart + 16, payloadStart + payloadLength, out var riff, out var riffLength, out error)) return false;

        try
        {
            var request = new DecodeRequest(riff.AsSpan(0, riffLength), default, DecodeOptions.Default, DecodeMode.DecodeAllocate);
            if (!WebpCodec.TryDecode(in request, out var result) || result.AllocatedRgba is null)
            {
                error = result.Error == DecodeError.None ? DecodeError.InvalidData : result.Error;
                return false;
            }

            // 子图实际尺寸必须与 ANMF 声明一致：声明 1000×1000 内嵌 2×2 码流时，
            // 按声明宽高计算子像素偏移会越界读。
            if (result.Info.Width != frameWidth || result.Info.Height != frameHeight)
            {
                error = DecodeError.InvalidData;
                return false;
            }

            var subPixels = result.AllocatedRgba;

            // 把子图贴到画布：blend 为真时按 alpha 混合，否则直接覆盖。
            for (var y = 0; y < frameHeight; y++)
            {
                var canvasY = top + y;
                if (canvasY < 0 || canvasY >= canvasHeight) continue;
                var canvasRow = canvas.AsSpan(canvasY * canvasWidth * 4, canvasWidth * 4);
                for (var x = 0; x < frameWidth; x++)
                {
                    var canvasX = left + x;
                    if (canvasX < 0 || canvasX >= canvasWidth) continue;

                    var sourceOffset = (y * frameWidth + x) * 4;
                    var targetOffset = canvasX * 4;
                    var alpha = subPixels[sourceOffset + 3];

                    if (!blend || alpha == 255)
                    {
                        canvasRow[targetOffset] = subPixels[sourceOffset];
                        canvasRow[targetOffset + 1] = subPixels[sourceOffset + 1];
                        canvasRow[targetOffset + 2] = subPixels[sourceOffset + 2];
                        canvasRow[targetOffset + 3] = alpha;
                    }
                    else if (alpha > 0)
                    {
                        // OVER（直通 alpha，WebP 动画规范）：alpha 与颜色分开合成（同 APNG）。
                        // outA = srcA + dstA·(255-srcA)/255；outC = (srcC·srcA + dstC·dstA·(255-srcA)/255) / outA。
                        // 舍入口径（T-F17，2026-12-04 取证后保留）：dstC·dstA·(255-srcA)/255 先整除截断再参与
                        // 分子，与一次舍入的浮点参考逐通道差 ≤1 LSB；与 APNG 侧同一口径，不做重舍入。
                        var targetAlpha = canvasRow[targetOffset + 3];
                        var inverse = 255 - alpha;
                        var outAlpha = alpha + targetAlpha * inverse / 255;
                        if (outAlpha == 0)
                        {
                            canvasRow[targetOffset] = 0;
                            canvasRow[targetOffset + 1] = 0;
                            canvasRow[targetOffset + 2] = 0;
                            canvasRow[targetOffset + 3] = 0;
                        }
                        else
                        {
                            for (var c = 0; c < 3; c++)
                            {
                                var weighted = (subPixels[sourceOffset + c] * alpha)
                                    + (canvasRow[targetOffset + c] * targetAlpha * inverse / 255);
                                canvasRow[targetOffset + c] = (byte)(weighted / outAlpha);
                            }

                            canvasRow[targetOffset + 3] = (byte)outAlpha;
                        }
                    }
                }
            }
        }
        finally
        {
            BufferPool.Return(riff);
        }

        return true;
    }
}
