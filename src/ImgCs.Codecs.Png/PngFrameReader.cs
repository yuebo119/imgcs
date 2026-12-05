// APNG 帧枚举（ADR-019）：解析 acTL / fcTL / fdAT，按 APNG 规范合成到画布。
// 合成语义：dispose（none/background/previous）与 blend（source/over）两套标志。
using ImgCs.Core;
using ImgCs.Primitives.Memory;

namespace ImgCs.Codecs.Png;

internal static class PngFrameReader
{
    private const uint Actl = 0x6163544C; // acTL
    private const uint Fctl = 0x6663544C; // fcTL
    private const uint Fdat = 0x66644154; // fdAT
    private const uint Idat = 0x49444154; // IDAT
    private const uint Iend = 0x49454E44; // IEND

    public static bool TryEnumerate(
        ReadOnlyMemory<byte> data,
        ICollection<AnimationFrame> frames,
        out ImageInfo canvasInfo,
        out DecodeError error,
        in DecodeOptions options = default)
    {
        canvasInfo = default;
        error = DecodeError.UnsupportedFeature;
        var span = data.Span;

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
                            delayMs, disposeOp, blendOp, payloads, frames, ref frameCount, ref savedCanvas, out error))
                    {
                        return false;
                    }
                }

                if (length < 26) { error = DecodeError.InvalidData; return false; }
                frameWidth = (int)ReadUInt32(span, payloadStart + 4);
                frameHeight = (int)ReadUInt32(span, payloadStart + 8);
                if (!ImageSizeLimits.IsValid(frameWidth, frameHeight))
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
                sawFrameControl = true;
                payloads.Clear();
            }
            else if (type == Idat || type == Fdat)
            {
                // fdAT 的前 4 字节是序号，实际数据从 +4 开始
                var skip = type == Fdat ? 4 : 0;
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
                            delayMs, disposeOp, blendOp, payloads, frames, ref frameCount, ref savedCanvas, out error))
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

    private static bool EmitFrame(
        ReadOnlyMemory<byte> data,
        byte[] canvas,
        int canvasWidth,
        int canvasHeight,
        int bitDepth,
        int colorType,
        int interlace,
        byte[] palette,
        byte[] transparency,
        int left,
        int top,
        int frameWidth,
        int frameHeight,
        int delayMs,
        int disposeOp,
        int blendOp,
        List<(int Offset, int Length)> payloads,
        ICollection<AnimationFrame> frames,
        ref int frameCount,
        ref byte[]? savedCanvas,
        out DecodeError error)
    {
        error = DecodeError.None;
        if (frameWidth <= 0 || frameHeight <= 0) { error = DecodeError.InvalidData; return false; }

        // 把该帧的压缩数据拼成一条连续 IDAT 流，交给既有解码器解成 RGBA8。
        var totalLength = 0;
        foreach (var (_, length) in payloads) totalLength += length;
        if (totalLength <= 0) { error = DecodeError.InvalidData; return false; }

        var payload = BufferPool.Rent(totalLength);
        try
        {
            var offset = 0;
            foreach (var (start, length) in payloads)
            {
                data.Span.Slice(start, length).CopyTo(payload.AsSpan(offset));
                offset += length;
            }

            // 把该帧的压缩数据重建成一个完整 PNG 流，复用既有解码器。
            if (!TryBuildSubImagePng(
                    frameWidth, frameHeight, bitDepth, colorType, interlace,
                    palette, transparency,
                    payload.AsSpan(0, totalLength), out var subImage, out var subImageLength, out error))
            {
                return false;
            }

            byte[] subPixels;
            try
            {
                var request = new DecodeRequest(
                    subImage.AsSpan(0, subImageLength), default, DecodeOptions.Default, DecodeMode.DecodeAllocate);
                if (!PngCodec.TryDecode(in request, out var subResult) || subResult.AllocatedRgba is null)
                {
                    error = subResult.Error == DecodeError.None ? DecodeError.InvalidData : subResult.Error;
                    return false;
                }

                if (subResult.Info.Width != frameWidth || subResult.Info.Height != frameHeight)
                {
                    error = DecodeError.InvalidData;
                    return false;
                }

                subPixels = subResult.AllocatedRgba;
            }
            finally
            {
                BufferPool.Return(subImage);
            }

            if (disposeOp == 2)
            {
                savedCanvas ??= new byte[canvas.Length];
                canvas.CopyTo(savedCanvas, 0);
            }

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

                    if (blendOp == 0 || alpha == 255)
                    {
                        canvasRow[targetOffset] = subPixels[sourceOffset];
                        canvasRow[targetOffset + 1] = subPixels[sourceOffset + 1];
                        canvasRow[targetOffset + 2] = subPixels[sourceOffset + 2];
                        canvasRow[targetOffset + 3] = alpha;
                    }
                    else if (alpha > 0)
                    {
                        // OVER（直通 alpha，APNG 规范）：alpha 与颜色分开合成。
                        // outA = srcA + dstA·(255-srcA)/255；outC = (srcC·srcA + dstC·dstA·(255-srcA)/255) / outA。
                        // 原实现把 alpha 当第四通道一起插值，dstA=0 时 outA 变成 srcA²/255、颜色被乘 srcA。
                        // 舍入口径（T-F17，2026-12-04 取证后保留）：dstC·dstA·(255-srcA)/255 先整除截断再参与
                        // 分子，与一次舍入的浮点参考逐通道差 ≤1 LSB；APNG 无可用对照黑盒，不做重舍入，
                        // 口径以本注释与动画用例的锁定期望为准。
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

            frames.Add(new AnimationFrame(canvas.AsMemory().ToArray(), delayMs, left, top, frameWidth, frameHeight));
            frameCount++;

            if (disposeOp == 1)
            {
                // background：该帧区域恢复为透明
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
            else if (disposeOp == 2 && savedCanvas is not null)
            {
                savedCanvas.CopyTo(canvas, 0);
            }

            return true;
        }
        finally
        {
            BufferPool.Return(payload);
        }
    }

    /// <summary>
    /// 把一帧的压缩数据重建成完整 PNG 流：签名 + IHDR（帧尺寸）+ PLTE/tRNS（若画布有）+ IDAT + IEND。
    /// 复用既有解码器，避免为子帧单独写一条反滤波与展开路径。
    /// </summary>
    private static bool TryBuildSubImagePng(
        int frameWidth,
        int frameHeight,
        int bitDepth,
        int colorType,
        int interlace,
        byte[] palette,
        byte[] transparency,
        ReadOnlySpan<byte> compressed,
        out byte[] png,
        out int pngLength,
        out DecodeError error)
    {
        png = [];
        pngLength = 0;
        error = DecodeError.None;

        var paletteBytes = colorType == 3 ? palette.Length : 0;
        var transparencyBytes = transparency.Length > 0 ? transparency.Length : 0;
        var total = 8 + (12 + 13) // 签名 + IHDR
                    + (paletteBytes > 0 ? 12 + paletteBytes : 0)
                    + (transparencyBytes > 0 ? 12 + transparencyBytes : 0)
                    + 12 + compressed.Length // IDAT
                    + 12;                    // IEND

        var buffer = BufferPool.Rent(total);
        var position = 0;

        ReadOnlySpan<byte> signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        signature.CopyTo(buffer);
        position += 8;

        // IHDR
        position = WriteChunkHeader(buffer, position, 13, IhdrType);
        WriteUInt32Big(buffer, position, (uint)frameWidth);
        WriteUInt32Big(buffer, position + 4, (uint)frameHeight);
        buffer[position + 8] = (byte)bitDepth;
        buffer[position + 9] = (byte)colorType;
        buffer[position + 10] = 0; // 压缩方法
        buffer[position + 11] = 0; // 滤波方法
        buffer[position + 12] = (byte)interlace;
        position += 13;
        position = WriteChunkCrc(buffer, position - 13 - 4, 13);

        if (paletteBytes > 0)
        {
            position = WriteChunkHeader(buffer, position, paletteBytes, PlteType);
            palette.CopyTo(buffer.AsSpan(position));
            position += paletteBytes;
            position = WriteChunkCrc(buffer, position - paletteBytes - 4, paletteBytes);
        }

        if (transparencyBytes > 0)
        {
            position = WriteChunkHeader(buffer, position, transparencyBytes, TrnsType);
            transparency.CopyTo(buffer.AsSpan(position));
            position += transparencyBytes;
            position = WriteChunkCrc(buffer, position - transparencyBytes - 4, transparencyBytes);
        }

        position = WriteChunkHeader(buffer, position, compressed.Length, IdatType);
        compressed.CopyTo(buffer.AsSpan(position));
        position += compressed.Length;
        position = WriteChunkCrc(buffer, position - compressed.Length - 4, compressed.Length);

        position = WriteChunkHeader(buffer, position, 0, IendType);
        position = WriteChunkCrc(buffer, position - 4, 0);

        png = buffer;
        pngLength = total;
        return true;
    }

    private const uint IhdrType = 0x49484452;
    private const uint PlteType = 0x504C5445;
    private const uint TrnsType = 0x74524E53;
    private const uint IdatType = 0x49444154;
    private const uint IendType = 0x49454E44;

    private static int WriteChunkHeader(byte[] buffer, int position, int length, uint type)
    {
        WriteUInt32Big(buffer, position, (uint)length);
        WriteUInt32Big(buffer, position + 4, type);
        return position + 8;
    }

    /// <summary>从 <paramref name="typeOffset"/> 开始（type + data）计算 CRC 并写入。</summary>
    private static int WriteChunkCrc(byte[] buffer, int typeOffset, int dataLength)
    {
        var crc = Crc32.Compute(buffer.AsSpan(typeOffset, 4 + dataLength));
        WriteUInt32Big(buffer, typeOffset + 4 + dataLength, crc);
        return typeOffset + 8 + dataLength;
    }

    private static void WriteUInt32Big(byte[] buffer, int offset, uint value)
    {
        buffer[offset] = (byte)(value >> 24);
        buffer[offset + 1] = (byte)(value >> 16);
        buffer[offset + 2] = (byte)(value >> 8);
        buffer[offset + 3] = (byte)value;
    }

    private static uint ReadUInt32(ReadOnlySpan<byte> data, int offset) =>
        ((uint)data[offset] << 24) | ((uint)data[offset + 1] << 16) | ((uint)data[offset + 2] << 8) | data[offset + 3];

    private static ushort ReadUInt16(ReadOnlySpan<byte> data, int offset) =>
        (ushort)((data[offset] << 8) | data[offset + 1]);
}
