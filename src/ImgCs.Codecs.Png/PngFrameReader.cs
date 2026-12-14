// APNG 帧枚举（ADR-019）：解析 acTL / fcTL / fdAT，按 APNG 规范合成到画布。
// 合成语义：dispose（none/background/previous）与 blend（source/over）两套标志。
using System.Linq;
using ImgCs.Core;
using ImgCs.Primitives.Memory;

namespace ImgCs.Codecs.Png;

internal static partial class PngFrameReader
{
    private const uint Actl = 0x6163544C; // acTL
    private const uint Fctl = 0x6663544C; // fcTL
    private const uint Fdat = 0x66644154; // fdAT
    private const uint Idat = 0x49444154; // IDAT
    private const uint Iend = 0x49454E44; // IEND

    public static bool TryEnumerate(
        ReadOnlySpan<byte> data,
        ICollection<AnimationFrame> frames,
        out ImageInfo canvasInfo,
        out DecodeError error,
        in DecodeOptions options = default)
    {
        // TP08/P1-G08：失败回滚本轮新增帧（与 Gif/WebpFrameReader 同口径）。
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

        if (span.Length < 8)
        {
            error = DecodeError.InvalidSignature;
            return false;
        }

        // 先扫一遍确认 acTL 存在并取画布尺寸。
        if (!PngParser.TryParse(span, out var plan, out var parseError))
        {
            error = parseError;
            return false;
        }

        var hasAnimation = false;
        var position = 8;
        while (position + 12 <= span.Length)
        {
            var length = (int)ReadUInt32(span, position);
            if (position + 12L + length > span.Length) break;
            var type = ReadUInt32(span, position + 4);
            if (type == Actl) { hasAnimation = true; break; }
            if (type == Idat || type == Iend) break;
            position += 12 + length;
        }

        if (!hasAnimation)
        {
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        // ADR-019：画布尺寸受调用方的 MaxEdge/MaxPixels 约束。
        if (!options.IsValid(plan.Width, plan.Height))
        {
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        canvasInfo = new ImageInfo(ImageFormat.Png, plan.Width, plan.Height, (byte)plan.BitDepth,
            hasAlpha: plan.ColorType is 4 or 6 || plan.HasTransparency, isInterlaced: plan.Interlace == 1);

        var canvasPalette = plan.Palette.ToArray();
        var canvasTransparency = plan.Transparency.ToArray();
        var canvas = new byte[plan.Width * plan.Height * 4];
        byte[]? savedCanvas = null;
        var frameCount = 0;

        // fcTL 状态
        var frameWidth = 0;
        var frameHeight = 0;
        var frameLeft = 0;
        var frameTop = 0;
        var delayMs = 0;
        var disposeOp = 0;
        var blendOp = 0;
        var sawFrameControl = false;
        var expectedSequence = 0u;

        // 收集当前帧的 IDAT / fdAT 载荷（按 chunk 记录偏移与长度）
        var payloads = new List<(int Offset, int Length)>();

        position = 8;
        while (position + 12 <= span.Length)
        {
            var length = (int)ReadUInt32(span, position);
            if (length < 0 || position + 12L + length > span.Length) { error = DecodeError.Truncated; return false; }
            var type = ReadUInt32(span, position + 4);
            var payloadStart = position + 8;

            if (type == Fctl)
            {
                // 遇到新的 fcTL：先收尾上一帧。
                if (sawFrameControl && payloads.Count > 0)
                {
                    if (!EmitFrame(
                            data, canvas, plan.Width, plan.Height, plan.BitDepth, plan.ColorType, plan.Interlace,
                            canvasPalette, canvasTransparency,
                            frameLeft, frameTop, frameWidth, frameHeight,
                            delayMs, disposeOp, blendOp, payloads, frames, ref frameCount, ref savedCanvas, options, out error))
                    {
                        return false;
                    }
                }

                if (length < 26) { error = DecodeError.InvalidData; return false; }
                // 审计修复（2026-12-14）：fcTL/fdAT 序号必须从 0 起连续递增，断档属数据非法。
                if (ReadUInt32(span, payloadStart) != expectedSequence) { error = DecodeError.InvalidData; return false; }
                expectedSequence++;
                frameWidth = (int)ReadUInt32(span, payloadStart + 4);
                frameHeight = (int)ReadUInt32(span, payloadStart + 8);
                if (!ImageSizeLimits.IsValidAboveDefault(frameWidth, frameHeight))
                {
                    error = frameWidth <= 0 || frameHeight <= 0 ? DecodeError.InvalidData : DecodeError.DimensionTooLarge;
                    return false;
                }

                frameLeft = (int)ReadUInt32(span, payloadStart + 12);
                frameTop = (int)ReadUInt32(span, payloadStart + 16);
                var delayNum = (int)ReadUInt16(span, payloadStart + 20);
                var delayDen = (int)ReadUInt16(span, payloadStart + 22);
                if (delayDen == 0) delayDen = 100;
                delayMs = (int)Math.Round(delayNum * 1000.0 / delayDen);
                disposeOp = span[payloadStart + 24];
                blendOp = span[payloadStart + 25];
                // 处置 0..2、混合 0..1，其余值属数据非法（旧实现 blendOp 按 OVER 兜底）。
                if (disposeOp > 2 || blendOp > 1) { error = DecodeError.InvalidData; return false; }
                sawFrameControl = true;
                payloads.Clear();
            }
            else if (type == Idat || type == Fdat)
            {
                // fdAT 的前 4 字节是序号，实际数据从 +4 开始。
                var skip = 0;
                if (type == Fdat)
                {
                    if (length < 4) { error = DecodeError.InvalidData; return false; }
                    if (ReadUInt32(span, payloadStart) != expectedSequence) { error = DecodeError.InvalidData; return false; }
                    expectedSequence++;
                    skip = 4;
                }

                if (length > skip) payloads.Add((payloadStart + skip, length - skip));
            }
            else if (type == Iend)
            {
                // 收尾最后一帧后结束。
                if (sawFrameControl && payloads.Count > 0)
                {
                    if (!EmitFrame(
                            data, canvas, plan.Width, plan.Height, plan.BitDepth, plan.ColorType, plan.Interlace,
                            canvasPalette, canvasTransparency,
                            frameLeft, frameTop, frameWidth, frameHeight,
                            delayMs, disposeOp, blendOp, payloads, frames, ref frameCount, ref savedCanvas, options, out error))
                    {
                        return false;
                    }
                }

                break;
            }

            position += 12 + length;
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
    /// 轻量动画信息（ADR-032）：读 acTL 的 num_frames / num_plays，不解压像素。
    /// 无 acTL 的静态 PNG 返回 1 帧、循环 0。
    /// </summary>
    public static bool TryReadAnimationInfo(ReadOnlySpan<byte> data, out AnimationInfo info, out DecodeError error)
    {
        info = default;
        if (!PngParser.TryParse(data, out var plan, out error)) return false;

        var frameCount = 1;
        var loopCount = 0;
        var position = 8;
        while (position + 12 <= data.Length)
        {
            var length = ReadUInt32(data, position);
            if (position + 12L + length > data.Length) { error = DecodeError.Truncated; return false; }
            var type = ReadUInt32(data, position + 4);
            if (type == Actl)
            {
                if (length < 8) { error = DecodeError.InvalidData; return false; }
                var declaredFrames = ReadUInt32(data, position + 8);
                var declaredPlays = ReadUInt32(data, position + 12);
                if (declaredFrames == 0 || declaredFrames > int.MaxValue || declaredPlays > int.MaxValue)
                {
                    error = DecodeError.InvalidData;
                    return false;
                }

                frameCount = (int)declaredFrames;
                loopCount = (int)declaredPlays;
                break;
            }

            if (type == Idat || type == Iend) break;
            position = (int)(position + 12L + length);
        }

        info = new AnimationInfo(ImageFormat.Png, plan.Width, plan.Height, frameCount, loopCount);
        error = DecodeError.None;
        return true;
    }

    private static uint ReadUInt32(ReadOnlySpan<byte> data, int offset) =>
        ((uint)data[offset] << 24) | ((uint)data[offset + 1] << 16) | ((uint)data[offset + 2] << 8) | data[offset + 3];

    private static ushort ReadUInt16(ReadOnlySpan<byte> data, int offset) =>
        (ushort)((data[offset] << 8) | data[offset + 1]);
}
