// APNG 帧序列编码（ADR-031）：acTL + 每帧 fcTL/IDAT 或 fcTL/fdAT；ADR-035（IR-08）起按帧差写变化矩形。
using System.IO.Compression;
using ImgCs.Core;
using ImgCs.Core.Animation;
using ImgCs.Primitives.Memory;

namespace ImgCs.Codecs.Png;

internal static partial class PngCodec
{
    /// <summary>APNG 帧序列的容量上界：单帧上界 × 帧数 + 容器/块头开销。</summary>
    public static int GetFramesMaxEncodedSize(int width, int height, int frameCount)
    {
        var perFrame = (long)GetMaxEncodedSize(width, height);
        var total = 8L + 25 + 20 + 12; // 签名 + IHDR + acTL + IEND
        total += frameCount * (38 + 16 + perFrame); // fcTL + fdAT 头 + 单帧上界
        return (int)Math.Min(int.MaxValue, total);
    }

    public static bool TryEncodeFrames(
        ReadOnlySpan<AnimationFrame> frames,
        int canvasWidth,
        int canvasHeight,
        in ApngEncodeOptions options,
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

        var expectedBytes = (long)canvasWidth * canvasHeight * 4;
        foreach (var frame in frames)
        {
            if (frame.Pixels.Length != expectedBytes)
            {
                error = EncodeError.InvalidArgument;
                return false;
            }
        }

        var zlibLevel = options.CompressionLevel == PngCompressionLevel.Best
            ? CompressionLevel.SmallestSize
            : CompressionLevel.Optimal;

        // 元数据（ADR-035，IR-02）：单帧写进该帧的 IHDR 之后；多帧在文件级 IHDR 之后写一次。
        var metadata = MetadataWriter.ApplyPolicy(options.Metadata, options.MetadataPolicy, out warnings);
        var metadataOverhead = (int)PngMetadataWriter.GetOverhead(metadata);

        // 单帧：静态 PNG（无 acTL/fcTL/fdAT），与 TryEncodePng 的产物语义一致。
        if (frames.Length == 1)
        {
            var rgba = frames[0].Pixels.Span;
            var format = ChooseColorType(rgba, canvasWidth, canvasHeight, canvasWidth * 4, default);
            if (format.ColorType < 0)
            {
                error = EncodeError.CannotEncode;
                return false;
            }

            var singleBound = GetMaxEncodedSize(canvasWidth, canvasHeight) + metadataOverhead;
            var singleBuffer = RentLarge(singleBound);
            try
            {
                var singleWritten = Encode(rgba, canvasWidth, canvasHeight, canvasWidth * 4, format, 0, zlibLevel, singleBuffer, metadata, out var singleWarnings);
                warnings |= singleWarnings;
                if (!EncodeDestinationGuard.Ensure(destination, singleWritten, out bytesWritten, out error)) return false;
                singleBuffer.AsSpan(0, singleWritten).CopyTo(destination);
                return true;
            }
            finally
            {
                LargePool.Return(singleBuffer);
            }
        }

        var bound = GetFramesMaxEncodedSize(canvasWidth, canvasHeight, frames.Length) + metadataOverhead;
        byte[]? scratchOutput = null;
        var target = destination;
        if (destination.Length < bound)
        {
            // 容量不足的慢路径：先按上界编码，拿到实际所需长度后再按两段式约定回填。
            scratchOutput = RentLarge(bound);
            target = scratchOutput;
        }

        var frameBound = GetMaxEncodedSize(canvasWidth, canvasHeight);
        var frameBuffer = RentLarge(frameBound);
        try
        {
            WriteSignature(target);
            var position = 8;
            position = WriteIhdr(target, position, canvasWidth, canvasHeight, colorType: 6, bitDepth: 8);
            if (!metadata.IsEmpty)
            {
                position = PngMetadataWriter.Write(target, position, metadata, out var writeWarnings);
                warnings |= writeWarnings;
            }

            Span<byte> actl = stackalloc byte[8];
            WriteUInt32Big(actl, 0, (uint)frames.Length);
            WriteUInt32Big(actl, 4, (uint)options.LoopCount);
            position = WriteChunk(target, position, 0x6163544C, actl); // 'acTL'

            var sequence = 0u;
            Span<byte> fctl = stackalloc byte[26];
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
                        rectX = rect.X;
                        rectY = rect.Y;
                        rectWidth = rect.Width;
                        rectHeight = rect.Height;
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

                var format = new ChosenFormat(6, 8, null, null, null);
                var frameWritten = Encode(rgba, rectWidth, rectHeight, rectWidth * 4, format, 0, zlibLevel, frameBuffer, ImageMetadata.Empty, out _);

                WriteUInt32Big(fctl, 0, sequence++);
                WriteUInt32Big(fctl, 4, (uint)rectWidth);
                WriteUInt32Big(fctl, 8, (uint)rectHeight);
                WriteUInt32Big(fctl, 12, (uint)rectX);
                WriteUInt32Big(fctl, 16, (uint)rectY);
                var (delayNum, delayDen) = DelayToApng(frames[i].DelayMilliseconds);
                fctl[20] = (byte)(delayNum >> 8);
                fctl[21] = (byte)delayNum;
                fctl[22] = (byte)(delayDen >> 8);
                fctl[23] = (byte)delayDen;
                fctl[24] = 0; // dispose_op = NONE
                fctl[25] = 0; // blend_op = SOURCE
                position = WriteChunk(target, position, 0x6663544C, fctl); // 'fcTL'

                // 帧 PNG 的 IDAT 载荷即帧压缩流；一次写出（编码器只产生一个 IDAT）。
                var scan = 8;
                while (scan + 12 <= frameWritten)
                {
                    var length = (int)ReadUInt32Big(frameBuffer, scan);
                    if (scan + 12 + length > frameWritten) break;
                    var type = ReadUInt32Big(frameBuffer, scan + 4);
                    if (i == 0)
                    {
                        if (type == 0x49444154) // 'IDAT'
                        {
                            position = WriteChunk(target, position, type, frameBuffer.AsSpan(scan + 8, length));
                        }
                    }
                    else if (type == 0x49444154)
                    {
                        // 后续帧：fdAT = 4 字节序号 + 与 IDAT 相同的压缩数据。
                        var fdatHeader = 4;
                        var fdst = target.Slice(position + 8, fdatHeader + length);
                        WriteUInt32Big(fdst, 0, sequence++);
                        frameBuffer.AsSpan(scan + 8, length).CopyTo(fdst[4..]);
                        WriteChunkWithLength(target, ref position, 0x66644154, fdatHeader + length, fdst);
                    }

                    scan += 12 + length;
                    if (type == 0x49454E44) break;
                }
            }

            position = WriteChunk(target, position, 0x49454E44, []); // IEND

            if (!EncodeDestinationGuard.Ensure(destination, position, out bytesWritten, out error)) return false;
            target[..position].CopyTo(destination);
            return true;
        }
        finally
        {
            if (scratchOutput is not null) LargePool.Return(scratchOutput);
            LargePool.Return(frameBuffer);
        }
    }

    private static (ushort Num, ushort Den) DelayToApng(int milliseconds)
    {
        if (milliseconds <= 0) return (0, 1000);
        if (milliseconds <= ushort.MaxValue) return ((ushort)milliseconds, 1000);
        return (ushort.MaxValue, 1000);
    }

    private static uint ReadUInt32Big(ReadOnlySpan<byte> data, int offset) =>
        ((uint)data[offset] << 24) | ((uint)data[offset + 1] << 16) | ((uint)data[offset + 2] << 8) | data[offset + 3];

    private static void WriteUInt32Big(Span<byte> destination, int offset, uint value)
    {
        destination[offset] = (byte)(value >> 24);
        destination[offset + 1] = (byte)(value >> 16);
        destination[offset + 2] = (byte)(value >> 8);
        destination[offset + 3] = (byte)value;
    }

    /// <summary>写入「载荷已就位于 position+8」的块（fdAT 的序号先写在数据区）。</summary>
    private static void WriteChunkWithLength(Span<byte> destination, ref int position, uint type, int payloadLength, Span<byte> payload)
    {
        destination[position] = (byte)(payloadLength >> 24);
        destination[position + 1] = (byte)(payloadLength >> 16);
        destination[position + 2] = (byte)(payloadLength >> 8);
        destination[position + 3] = (byte)payloadLength;
        destination[position + 4] = (byte)(type >> 24);
        destination[position + 5] = (byte)(type >> 16);
        destination[position + 6] = (byte)(type >> 8);
        destination[position + 7] = (byte)type;
        payload.CopyTo(destination.Slice(position + 8));
        var crc = Crc32.Compute(destination.Slice(position + 4, 4 + payloadLength));
        var crcOffset = position + 8 + payloadLength;
        destination[crcOffset] = (byte)(crc >> 24);
        destination[crcOffset + 1] = (byte)(crc >> 16);
        destination[crcOffset + 2] = (byte)(crc >> 8);
        destination[crcOffset + 3] = (byte)crc;
        position = crcOffset + 4;
    }
}
