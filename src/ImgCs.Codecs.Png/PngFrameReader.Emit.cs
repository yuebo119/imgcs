// APNG 帧合成（file-size 门禁拆分）：子图解码与画布合成、处置。
using ImgCs.Core;
using ImgCs.Primitives.Memory;

namespace ImgCs.Codecs.Png;

internal static partial class PngFrameReader
{
    private static bool EmitFrame(
        ReadOnlySpan<byte> data,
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
        in DecodeOptions options,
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
                data.Slice(start, length).CopyTo(payload.AsSpan(offset));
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
                // 审计修复（2026-12-14）：子帧解码透传调用方的收紧限额（MaxEdge/MaxPixels/
                // MaxInputBytes/工作集预算），旧实现恒用 Default，小画布声明大子帧可超额分配。
                var request = new DecodeRequest(
                    subImage.AsSpan(0, subImageLength), default, options, DecodeMode.DecodeAllocate);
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
}
