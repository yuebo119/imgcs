// WebP 动画帧枚举（ADR-019）：解析 ANMF 块，把每帧子图拼成独立 RIFF 后复用静态解码器。
// 合成语义按 WebP 容器规范：blend（是否与画布混合）与 dispose（处置方式）两套标志。
using System.Linq;
using ImgCs.Core;
using ImgCs.Primitives.Memory;

namespace ImgCs.Codecs.Webp;

internal static class WebpFrameReader
{
    private static ReadOnlySpan<byte> Anf => "ANMF"u8;

    private static ReadOnlySpan<byte> Ani => "ANIM"u8;

    private static ReadOnlySpan<byte> Vp8x => "VP8X"u8;

    public static bool TryEnumerate(
        ReadOnlySpan<byte> data,
        ICollection<AnimationFrame> frames,
        out ImageInfo canvasInfo,
        out DecodeError error,
        in DecodeOptions options = default)
    {
        // TP08/P1-G08：失败回滚本轮新增帧（与 Gif/PngFrameReader 同口径）。
        var initialCount = frames.Count;
        if (!TryEnumerateCore(data, frames, out canvasInfo, out error, options))
        {
            while (frames.Count > initialCount) frames.Remove(frames.Last());
            return false;
        }

        return true;
    }

    private static bool TryEnumerateCore(
        ReadOnlySpan<byte> data,
        ICollection<AnimationFrame> frames,
        out ImageInfo canvasInfo,
        out DecodeError error,
        in DecodeOptions options)
    {
        canvasInfo = default;
        error = DecodeError.UnsupportedFeature;
        var span = data;

        if (span.Length < 12 || !span[..4].SequenceEqual("RIFF"u8) || !span.Slice(8, 4).SequenceEqual("WEBP"u8))
        {
            error = DecodeError.InvalidSignature;
            return false;
        }

        // 先找 VP8X 拿画布尺寸，并确认 ANIM 标志存在。
        var canvasWidth = 0;
        var canvasHeight = 0;
        var hasAnimation = false;
        var hasAlphaFlag = false;
        var position = 12;
        var riffEnd = Math.Min(span.Length, (long)ReadUInt32(span, 4) + 8);

        while (position + 8 <= riffEnd)
        {
            var fourCc = span.Slice(position, 4);
            var chunkSize = ReadUInt32(span, position + 4);
            var payloadStart = position + 8;
            if (payloadStart + (long)chunkSize > riffEnd) break;

            if (fourCc.SequenceEqual(Vp8x) && chunkSize >= 10)
            {
                var flags = span[payloadStart];
                hasAnimation = (flags & 0x02) != 0;
                hasAlphaFlag = (flags & 0x10) != 0;
                canvasWidth = (int)ReadUInt24(span, payloadStart + 4) + 1;
                canvasHeight = (int)ReadUInt24(span, payloadStart + 7) + 1;
            }
            else if (fourCc.SequenceEqual(Ani))
            {
                hasAnimation = true;
            }

            position = (int)(payloadStart + chunkSize + (chunkSize & 1));
        }

        if (!hasAnimation || canvasWidth <= 0 || canvasHeight <= 0)
        {
            // 不是动画 WebP：让调用方退回单帧路径。
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        // VP8X 画布是 24 位字段（最大 16777216），乘积必须过全库尺寸上限，否则分配溢出。
        if (!ImageSizeLimits.IsValidAboveDefault(canvasWidth, canvasHeight) || !options.IsValid(canvasWidth, canvasHeight))
        {
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        canvasInfo = new ImageInfo(ImageFormat.Webp, canvasWidth, canvasHeight, 8, hasAlphaFlag, isInterlaced: false);

        var canvas = new byte[canvasWidth * canvasHeight * 4];
        var frameCount = 0;

        position = 12;
        while (position + 8 <= riffEnd)
        {
            var fourCc = span.Slice(position, 4);
            var chunkSize = ReadUInt32(span, position + 4);
            var payloadStart = position + 8;
            if (payloadStart + (long)chunkSize > riffEnd) break;

            if (fourCc.SequenceEqual(Anf) && chunkSize >= 16)
            {
                if (!TryReadAnmf(
                        data, canvas, canvasWidth, canvasHeight,
                        payloadStart, (int)chunkSize, frames, ref frameCount, out error))
                {
                    return false;
                }
            }

            position = (int)(payloadStart + chunkSize + (chunkSize & 1));
        }

        if (frameCount == 0)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        error = DecodeError.None;
        return true;
    }

    /// <summary>
    /// 轻量动画信息（ADR-032）：读 VP8X 画布、ANIM 循环次数与 ANMF 个数，不解码帧。
    /// 静态 WebP 返回 UnsupportedFeature，由门面按单帧查询降级。
    /// </summary>
    public static bool TryReadAnimationInfo(ReadOnlySpan<byte> data, out AnimationInfo info, out DecodeError error)
    {
        info = default;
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

        info = new AnimationInfo(ImageFormat.Webp, file.CanvasWidth, file.CanvasHeight, file.FrameCount, file.LoopCount);
        error = DecodeError.None;
        return true;
    }

    /// <summary>
    /// ANMF 载荷（20 字节头 + 子块）：
    /// X(3) Y(3) W-1(3) H-1(3) duration(3) flags(1)，随后是 ALPH / VP8 / VP8L 子块。
    /// X/Y 以 2 像素为单位。
    /// </summary>
    private static bool TryReadAnmf(
        ReadOnlySpan<byte> data,
        byte[] canvas,
        int canvasWidth,
        int canvasHeight,
        int payloadStart,
        int payloadLength,
        ICollection<AnimationFrame> frames,
        ref int frameCount,
        out DecodeError error)
    {
        error = DecodeError.None;
        var span = data;

        var left = (int)ReadUInt24(span, payloadStart) * 2;
        var top = (int)ReadUInt24(span, payloadStart + 3) * 2;
        var frameWidth = (int)ReadUInt24(span, payloadStart + 6) + 1;
        var frameHeight = (int)ReadUInt24(span, payloadStart + 9) + 1;
        var durationMs = (int)ReadUInt24(span, payloadStart + 12);
        var flags = span[payloadStart + 15];
        var blend = (flags & 0x02) == 0;      // 0 表示与画布混合
        var disposeToBackground = (flags & 0x01) != 0;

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

            frames.Add(new AnimationFrame(canvas.AsMemory().ToArray(), durationMs, left, top, frameWidth, frameHeight));
            frameCount++;
        }
        finally
        {
            BufferPool.Return(riff);
        }

        if (disposeToBackground)
        {
            // WebP 的 dispose-to-background 是「该帧区域恢复为透明」。
            for (var y = 0; y < frameHeight; y++)
            {
                var canvasY = top + y;
                if (canvasY < 0 || canvasY >= canvasHeight) continue;
                var x0 = Math.Max(0, left);
                var x1 = Math.Min(canvasWidth, left + frameWidth);
                if (x1 <= x0) continue;
                canvas.AsSpan(canvasY * canvasWidth * 4 + x0 * 4, (x1 - x0) * 4).Clear();
            }
        }

        return true;
    }

    /// <summary>把子块区间重新包成 RIFF/WEBP 容器，供静态解码器使用。</summary>
    private static bool TryBuildFrameRiff(
        ReadOnlySpan<byte> span,
        int start,
        int end,
        out byte[] riff,
        out int riffLength,
        out DecodeError error)
    {
        riff = [];
        riffLength = 0;
        error = DecodeError.None;

        // 先算子块总长。
        var bodyLength = 0;
        var scan = start;
        var hasImage = false;
        while (scan + 8 <= end)
        {
            var fourCc = span.Slice(scan, 4);
            // 审计修复（2026-12-14）：>=2^31 的伪造长度转 int 变负会绕过下方越界检查，
            // 随后 Slice 负长度抛异常逃出 Try 契约。长度先按 long 校验。
            var sizeLong = (long)ReadUInt32(span, scan + 4);
            if (scan + 8L + sizeLong > end) break;
            var size = (int)sizeLong;
            var padded = size + (size & 1);
            if (fourCc.SequenceEqual("VP8 "u8) || fourCc.SequenceEqual("VP8L"u8)) hasImage = true;
            bodyLength += 8 + padded;
            scan += 8 + padded;
        }

        if (!hasImage || bodyLength == 0)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        var total = 12 + bodyLength;
        var buffer = BufferPool.Rent(total);
        buffer[0] = (byte)'R';
        buffer[1] = (byte)'I';
        buffer[2] = (byte)'F';
        buffer[3] = (byte)'F';
        WriteUInt32(buffer, 4, (uint)(total - 8));
        buffer[8] = (byte)'W';
        buffer[9] = (byte)'E';
        buffer[10] = (byte)'B';
        buffer[11] = (byte)'P';

        var offset = 12;
        scan = start;
        while (scan + 8 <= end)
        {
            var size = (int)ReadUInt32(span, scan + 4);
            var padded = size + (size & 1);
            if (scan + 8 + padded > end) break;
            span.Slice(scan, 8 + size).CopyTo(buffer.AsSpan(offset));
            if ((size & 1) != 0) buffer[offset + 8 + size] = 0;
            offset += 8 + padded;
            scan += 8 + padded;
        }

        riff = buffer;
        riffLength = total;
        return true;
    }

    private static uint ReadUInt32(ReadOnlySpan<byte> data, int offset) =>
        (uint)(data[offset] | (data[offset + 1] << 8) | (data[offset + 2] << 16) | (data[offset + 3] << 24));

    private static uint ReadUInt24(ReadOnlySpan<byte> data, int offset) =>
        (uint)(data[offset] | (data[offset + 1] << 8) | (data[offset + 2] << 16));

    private static void WriteUInt32(byte[] buffer, int offset, uint value)
    {
        buffer[offset] = (byte)value;
        buffer[offset + 1] = (byte)(value >> 8);
        buffer[offset + 2] = (byte)(value >> 16);
        buffer[offset + 3] = (byte)(value >> 24);
    }
}
