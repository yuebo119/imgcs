// WebP 容器解析（RIFF）：VP8 / VP8L / VP8X / ALPH / ANIM / ANMF 块分派。
using ImgCs.Core;

namespace ImgCs.Codecs.Webp;

/// <summary>
/// 块目录：只记各块在输入缓冲中的偏移与长度，不复制载荷。
/// 旧实现按块 <c>ToArray()</c>，每轮解码复制一份压缩数据（白噪 1920×1080 即 8.29 MB/次），
/// 是 ADR-003 分配预算里剩余的最大项。
/// </summary>
internal readonly struct WebpFile
{
    public readonly bool HasLossless;
    public readonly int LosslessOffset;
    public readonly int LosslessLength;
    public readonly int LossyOffset;
    public readonly int LossyLength;
    public readonly int AlphaOffset;
    public readonly int AlphaLength;

    // VP8X / 动画容器（ADR-032）：画布、标志与 ANIM/ANMF 摘要。
    public readonly bool HasVp8x;
    public readonly byte Vp8xFlags;
    public readonly int CanvasWidth;
    public readonly int CanvasHeight;
    public readonly bool HasAnim;
    public readonly int LoopCount;
    public readonly int FrameCount;

    public WebpFile(
        bool hasLossless,
        int losslessOffset,
        int losslessLength,
        int lossyOffset,
        int lossyLength,
        int alphaOffset,
        int alphaLength,
        bool hasVp8x,
        byte vp8xFlags,
        int canvasWidth,
        int canvasHeight,
        bool hasAnim,
        int loopCount,
        int frameCount)
    {
        HasLossless = hasLossless;
        LosslessOffset = losslessOffset;
        LosslessLength = losslessLength;
        LossyOffset = lossyOffset;
        LossyLength = lossyLength;
        AlphaOffset = alphaOffset;
        AlphaLength = alphaLength;
        HasVp8x = hasVp8x;
        Vp8xFlags = vp8xFlags;
        CanvasWidth = canvasWidth;
        CanvasHeight = canvasHeight;
        HasAnim = hasAnim;
        LoopCount = loopCount;
        FrameCount = frameCount;
    }

    /// <summary>VP8X animation 标志（bit 1）。</summary>
    public bool HasAnimationFlag => HasVp8x && (Vp8xFlags & 0x02) != 0;

    /// <summary>VP8X alpha 标志（bit 4）。</summary>
    public bool HasAlphaFlag => HasVp8x && (Vp8xFlags & 0x10) != 0;

    /// <summary>是否存在可解码的静态位流（VP8/VP8L）。</summary>
    public bool HasImageData => HasLossless || LossyLength > 0;

    /// <summary>是否是带动画容器的合法形态（VP8X/ANIM/ANMF 任一存在）。</summary>
    public bool IsAnimationContainer => HasVp8x && (HasAnimationFlag || HasAnim || FrameCount > 0);
}

internal static class WebpContainer
{
    private const int Vp8xFlagsOffset = 0;
    private const int Vp8xCanvasWidthOffset = 4;
    private const int Vp8xCanvasHeightOffset = 7;

    public static bool TryParse(ReadOnlySpan<byte> data, out WebpFile file, out DecodeError error)
    {
        file = default;
        var hasLossless = false;
        var losslessOffset = 0;
        var losslessLength = 0;
        var lossyOffset = 0;
        var lossyLength = 0;
        var alphaOffset = 0;
        var alphaLength = 0;
        var hasVp8x = false;
        byte vp8xFlags = 0;
        var canvasWidth = 0;
        var canvasHeight = 0;
        var hasAnim = false;
        var loopCount = 0;
        var frameCount = 0;
        error = DecodeError.None;

        if (data.Length < 12 || !data[..4].SequenceEqual("RIFF"u8) || !data.Slice(8, 4).SequenceEqual("WEBP"u8))
        {
            error = DecodeError.InvalidSignature;
            return false;
        }

        var position = 12;
        while (position + 8 <= data.Length)
        {
            var fourCc = data.Slice(position, 4);
            long size = (uint)(data[position + 4] | data[position + 5] << 8 | data[position + 6] << 16 | data[position + 7] << 24);
            if (position + 8L + size > data.Length)
            {
                error = DecodeError.Truncated;
                return false;
            }

            var chunkSize = (int)size;
            var payloadOffset = position + 8;
            if (fourCc.SequenceEqual("VP8L"u8))
            {
                hasLossless = true;
                losslessOffset = payloadOffset;
                losslessLength = chunkSize;
            }
            else if (fourCc.SequenceEqual("VP8 "u8))
            {
                lossyOffset = payloadOffset;
                lossyLength = chunkSize;
            }
            else if (fourCc.SequenceEqual("ALPH"u8))
            {
                alphaOffset = payloadOffset;
                alphaLength = chunkSize;
            }
            else if (fourCc.SequenceEqual("VP8X"u8))
            {
                if (chunkSize < 10) { error = DecodeError.InvalidData; return false; }
                var payload = data.Slice(payloadOffset, chunkSize);
                hasVp8x = true;
                vp8xFlags = payload[Vp8xFlagsOffset];
                canvasWidth = ReadUInt24(payload, Vp8xCanvasWidthOffset) + 1;
                canvasHeight = ReadUInt24(payload, Vp8xCanvasHeightOffset) + 1;
                if (!ImageSizeLimits.IsValidAboveDefault(canvasWidth, canvasHeight))
                {
                    error = DecodeError.DimensionTooLarge;
                    return false;
                }
            }
            else if (fourCc.SequenceEqual("ANIM"u8))
            {
                if (chunkSize < 6) { error = DecodeError.InvalidData; return false; }
                hasAnim = true;
                loopCount = data[payloadOffset + 4] | data[payloadOffset + 5] << 8;
            }
            else if (fourCc.SequenceEqual("ANMF"u8))
            {
                // ANMF 帧头固定 16 字节（帧矩形 + 时长 + 标志）。
                if (chunkSize < 16) { error = DecodeError.InvalidData; return false; }
                frameCount++;
            }

            position = (int)(position + 8L + size + (size & 1));
        }

        // 有 VP8X 但既无静态位流也无动画块：结构不完整。
        // 动画容器没有顶层 VP8/VP8L 是合法形态（位流在 ANMF 内），不在此拒绝（ADR-032 §3）。
        if (!hasLossless && lossyLength == 0)
        {
            var animationContainer = hasVp8x && ((vp8xFlags & 0x02) != 0 || hasAnim || frameCount > 0);
            if (!animationContainer)
            {
                error = DecodeError.InvalidData;
                return false;
            }
        }

        file = new WebpFile(
            hasLossless, losslessOffset, losslessLength,
            lossyOffset, lossyLength,
            alphaOffset, alphaLength,
            hasVp8x, vp8xFlags, canvasWidth, canvasHeight,
            hasAnim, loopCount, frameCount);
        return true;
    }

    private static int ReadUInt24(ReadOnlySpan<byte> data, int offset) =>
        data[offset] | data[offset + 1] << 8 | data[offset + 2] << 16;
}
