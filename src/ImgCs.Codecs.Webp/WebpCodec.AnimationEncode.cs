// 动画 WebP 帧序列编码（ADR-031）：RIFF + VP8X + ANIM + 每帧 ANMF（16 字节帧头 + VP8/VP8L/ALPH 子块）。
// 每帧复用静态编码器产物；ADR-035（IR-08）起按帧差写变化矩形，无变化帧写 1×1 占位。
using ImgCs.Codecs.Webp.Vp8;
using ImgCs.Core;
using ImgCs.Core.Animation;
using ImgCs.Primitives.Memory;

namespace ImgCs.Codecs.Webp;

internal static partial class WebpCodec
{
    private const int AnimationContainerOverhead = 12 + 18 + 14 + 16; // RIFF + VP8X + ANIM + 余量

    public static int GetAnimationMaxEncodedSize(int width, int height, int frameCount)
    {
        var perFrame = (long)GetMaxEncodedSize(width, height);
        var total = AnimationContainerOverhead + frameCount * (24 + perFrame); // ANMF 头 8 + 帧头 16
        return (int)Math.Min(int.MaxValue, total);
    }

    public static bool TryEncodeAnimation(
        ReadOnlySpan<AnimationFrame> frames,
        int canvasWidth,
        int canvasHeight,
        in WebpAnimationEncodeOptions options,
        Span<byte> destination,
        out int bytesWritten,
        out EncodeError error,
        out EncodeWarning warnings)
    {
        bytesWritten = 0;
        error = EncodeError.None;
        warnings = EncodeWarning.None;

        if (frames.Length == 0)
        {
            error = EncodeError.InvalidArgument;
            return false;
        }

        var expected = (long)canvasWidth * canvasHeight * 4;
        foreach (var frame in frames)
        {
            if (frame.Pixels.Length != expected)
            {
                error = EncodeError.InvalidArgument;
                return false;
            }
        }

        // 元数据（ADR-035，IR-02）：单帧写进静态容器；多帧在文件级 VP8X 之后写一次。
        var metadata = MetadataWriter.ApplyPolicy(options.Metadata, options.MetadataPolicy, out warnings);
        var metadataOverhead = (int)WebpMetadataWriter.GetChunkBytes(metadata) + (WebpMetadataWriter.HasAny(metadata) ? 18 : 0);

        // 单帧：静态编码（有损带 ALPH、无损 VP8L），不写 VP8X/ANIM/ANMF（ADR-031 §3）。
        if (frames.Length == 1)
        {
            var singleBound = GetMaxEncodedSize(canvasWidth, canvasHeight) + metadataOverhead;
            var singleBuffer = Vp8lEncoder.RentLarge(singleBound);
            try
            {
                if (!EncodeStaticFrame(frames[0].Pixels.Span, canvasWidth, canvasHeight, options, metadata, singleBuffer, out var singleLength, out error, out var singleWarnings))
                {
                    bytesWritten = singleLength;
                    warnings |= singleWarnings;
                    return false;
                }

                warnings |= singleWarnings;
                if (!EncodeDestinationGuard.Ensure(destination, singleLength, out bytesWritten, out error)) return false;
                singleBuffer.AsSpan(0, singleLength).CopyTo(destination);
                return true;
            }
            finally
            {
                Vp8lEncoder.ReturnLarge(singleBuffer);
            }
        }

        var hasAlpha = false;
        foreach (var frame in frames)
        {
            var pixels = frame.Pixels.Span;
            for (var i = 3; i < pixels.Length; i += 4)
            {
                if (pixels[i] != 255) { hasAlpha = true; break; }
            }

            if (hasAlpha) break;
        }

        var bound = GetAnimationMaxEncodedSize(canvasWidth, canvasHeight, frames.Length) + metadataOverhead;
        byte[]? scratchOutput = null;
        var target = destination;
        if (destination.Length < bound)
        {
            scratchOutput = Vp8lEncoder.RentLarge(bound);
            target = scratchOutput;
        }

        var frameBound = GetMaxEncodedSize(canvasWidth, canvasHeight);
        var frameBuffer = Vp8lEncoder.RentLarge(frameBound);
        try
        {
            var position = 0;
            WriteRiffHeader(target, ref position, frames.Length, canvasWidth, canvasHeight, options, hasAlpha, metadata, out var headerWarnings);
            warnings |= headerWarnings;

            var previousFrame = ReadOnlySpan<byte>.Empty;
            using var rectOwner = new PooledBuffer(canvasWidth * canvasHeight * 4);
            var rectBuffer = rectOwner.View;
            for (var i = 0; i < frames.Length; i++)
            {
                var canvas = frames[i].Pixels.Span;

                // 帧差（IR-08）：首帧整画布；后续帧只编码变化矩形，无变化写 1×1 占位（取画布原点像素）。
                int rectX = 0, rectY = 0, rectWidth = canvasWidth, rectHeight = canvasHeight;
                ReadOnlySpan<byte> rgba = canvas;
                if (i > 0)
                {
                    if (FrameDiff.TryGetChangedRect(previousFrame, canvas, canvasWidth, canvasHeight, out var rect))
                    {
                        // ANMF 的 x/y 以 2 像素为单位存储（WebP 容器规范）：写端必须把像素坐标
                        // 对齐到偶数（读端恒 *2），否则奇数偏移被读端放大成 2 倍而错位。
                        // 左/上取偶向下，宽/高补齐到覆盖原矩形。
                        rectX = rect.X & ~1;
                        rectY = rect.Y & ~1;
                        rectWidth = Math.Min(canvasWidth - rectX, rect.Width + (rect.X - rectX));
                        rectHeight = Math.Min(canvasHeight - rectY, rect.Height + (rect.Y - rectY));
                        FrameDiff.CopyRect(canvas, canvasWidth, rectX, rectY, rectWidth, rectHeight, rectBuffer);
                        rgba = rectBuffer[..(rectWidth * rectHeight * 4)];
                    }
                    else
                    {
                        rectWidth = 1;
                        rectHeight = 1;
                        rgba = canvas[..4];
                    }
                }

                previousFrame = canvas;

                var staticBytes = EncodeStaticFrame(rgba, rectWidth, rectHeight, options, ImageMetadata.Empty, frameBuffer, out var staticLength, out error, out _);
                if (!staticBytes) return false;

                position = WriteAnmf(target, position, rectX, rectY, rectWidth, rectHeight, frames[i].DelayMilliseconds, frameBuffer.AsSpan(0, staticLength), options.Lossless);
            }

            // RIFF 大小回填：总长 - 8（header 8 字节不计）。
            WriteInt32(target, 4, position - 8);

            if (!EncodeDestinationGuard.Ensure(destination, position, out bytesWritten, out error)) return false;
            target[..position].CopyTo(destination);
            return true;
        }
        finally
        {
            if (scratchOutput is not null) Vp8lEncoder.ReturnLarge(scratchOutput);
            Vp8lEncoder.ReturnLarge(frameBuffer);
        }
    }

    /// <summary>单帧：按选项走静态有损/无损编码，产物即最终容器（无 ANIM/ANMF）。</summary>
    private static bool EncodeStaticFrame(
        ReadOnlySpan<byte> rgba,
        int width,
        int height,
        in WebpAnimationEncodeOptions options,
        ImageMetadata metadata,
        byte[] buffer,
        out int length,
        out EncodeError error,
        out EncodeWarning warnings)
    {
        warnings = EncodeWarning.None;
        var destination = buffer.AsSpan();
        if (options.Lossless)
        {
            var losslessOptions = new WebpLosslessEncodeOptions { Metadata = metadata };
            var request = new EncodeRequest<WebpLosslessEncodeOptions>(new PixelSource(rgba, width, height, width * 4), destination, losslessOptions);
            if (!TryEncodeLossless(in request, out var result))
            {
                length = result.BytesWrittenOrRequired;
                error = result.Error;
                warnings = result.Warnings;
                return false;
            }

            length = result.BytesWrittenOrRequired;
            error = EncodeError.None;
            warnings = result.Warnings;
            return true;
        }

        var lossyRequest = new EncodeRequest<WebpLossyEncodeOptions>(
            new PixelSource(rgba, width, height, width * 4),
            destination,
            new WebpLossyEncodeOptions { Quality = options.Quality, Metadata = metadata });
        if (!TryEncodeLossy(in lossyRequest, out var lossyResult))
        {
            length = lossyResult.BytesWrittenOrRequired;
            error = lossyResult.Error;
            warnings = lossyResult.Warnings;
            return false;
        }

        length = lossyResult.BytesWrittenOrRequired;
        error = EncodeError.None;
        warnings = lossyResult.Warnings;
        return true;
    }

    private static void WriteRiffHeader(
        Span<byte> destination,
        ref int position,
        int frameCount,
        int canvasWidth,
        int canvasHeight,
        in WebpAnimationEncodeOptions options,
        bool hasAlpha,
        ImageMetadata metadata,
        out EncodeWarning warnings)
    {
        destination[0] = (byte)'R';
        destination[1] = (byte)'I';
        destination[2] = (byte)'F';
        destination[3] = (byte)'F';
        // RIFF 大小在最后回填。
        WriteInt32(destination, 4, 0);
        destination[8] = (byte)'W';
        destination[9] = (byte)'E';
        destination[10] = (byte)'B';
        destination[11] = (byte)'P';
        position = 12;

        position = WebpMetadataWriter.WriteVp8x(destination, position, WebpMetadataWriter.Flags(metadata, hasAlpha, hasAnimation: true), canvasWidth, canvasHeight);
        warnings = EncodeWarning.None;
        if (WebpMetadataWriter.HasAny(metadata))
        {
            position = WebpMetadataWriter.WriteChunks(destination, position, metadata, out warnings);
        }

        Span<byte> anim = stackalloc byte[6];
        anim.Clear();
        anim[4] = (byte)options.LoopCount;
        anim[5] = (byte)(options.LoopCount >> 8);
        position = WriteChunk(destination, position, "ANIM"u8, anim);
    }

    private static int WriteAnmf(
        Span<byte> destination,
        int position,
        int rectX,
        int rectY,
        int rectWidth,
        int rectHeight,
        int delayMilliseconds,
        ReadOnlySpan<byte> staticWebp,
        bool lossless)
    {
        // ANMF 载荷：16 字节帧头 + 静态位流子块（ALPH 可选 + VP8，或 VP8L）。
        // 审计修复（2026-12-14）：x/y 字段以 2 像素为单位，调用方已把矩形对齐到偶数（见帧差段），
        // 此处除以 2 才是规范单位；旧实现直写像素值，读端 *2 解释造成 2 倍偏移。
        var payloadStart = position + 8;
        var header = destination.Slice(payloadStart, 16);
        header.Clear();
        WriteUInt24(header, 0, rectX / 2);
        WriteUInt24(header, 3, rectY / 2);
        WriteUInt24(header, 6, rectWidth - 1);
        WriteUInt24(header, 9, rectHeight - 1);
        var duration = Math.Clamp(delayMilliseconds, 0, 0xFFFFFF);
        WriteUInt24(header, 12, duration);
        // bit0 dispose=0（none），bit1 blend=1（no-blend：整画布已合成，直接覆盖）。
        header[15] = 0x02;
        var payloadLength = 16;
        var scan = 12;
        while (scan + 8 <= staticWebp.Length)
        {
            var fourCc = staticWebp.Slice(scan, 4);
            var size = (int)((uint)(staticWebp[scan + 4] | staticWebp[scan + 5] << 8 | staticWebp[scan + 6] << 16 | staticWebp[scan + 7] << 24));
            var chunkEnd = scan + 8 + size;
            if (chunkEnd > staticWebp.Length) break;
            var padded = size + (size & 1);

            var copy = false;
            if (lossless)
            {
                copy = fourCc.SequenceEqual("VP8L"u8);
            }
            else
            {
                copy = fourCc.SequenceEqual("ALPH"u8) || fourCc.SequenceEqual("VP8 "u8);
            }

            if (copy)
            {
                var chunk = staticWebp.Slice(scan, 8 + size);
                chunk.CopyTo(destination.Slice(payloadStart + payloadLength, chunk.Length));
                payloadLength += chunk.Length;
                if ((size & 1) != 0)
                {
                    destination[payloadStart + payloadLength] = 0;
                    payloadLength++;
                }
            }

            scan = chunkEnd + (size & 1);
        }

        // 写 ANMF 块头（RIFF：FourCC + 小端长度 + 载荷，无 CRC），载荷已就位。
        destination[position] = (byte)'A';
        destination[position + 1] = (byte)'N';
        destination[position + 2] = (byte)'M';
        destination[position + 3] = (byte)'F';
        WriteInt32(destination, position + 4, payloadLength);
        var end = position + 8 + payloadLength;
        if ((payloadLength & 1) != 0)
        {
            destination[end] = 0;
            end++;
        }

        return end;
    }

    /// <summary>RIFF 块写出：FourCC + 小端长度 + 载荷 + 偶数字节填充（WebP 无 CRC 字段）。</summary>
    private static int WriteChunk(Span<byte> destination, int position, ReadOnlySpan<byte> fourCc, ReadOnlySpan<byte> payload)
    {
        fourCc.CopyTo(destination.Slice(position, 4));
        WriteInt32(destination, position + 4, payload.Length);
        payload.CopyTo(destination.Slice(position + 8));
        var end = position + 8 + payload.Length;
        if ((payload.Length & 1) != 0)
        {
            destination[end] = 0;
            end++;
        }

        return end;
    }

    private static void WriteUInt24(Span<byte> destination, int offset, int value)
    {
        destination[offset] = (byte)value;
        destination[offset + 1] = (byte)(value >> 8);
        destination[offset + 2] = (byte)(value >> 16);
    }
}
