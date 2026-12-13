// GIF 动画编码（ADR-030）：整画布输入帧 + 每帧局部调色板；ADR-035（IR-08）起按帧差写变化矩形，
// disposal=1（保留），无变化帧写 1×1 占位。
// 输入帧语义与 TryEnumerateFrames 输出对接：Pixels 是已合成到画布的完整 RGBA8。
using ImgCs.Core;
using ImgCs.Core.Animation;
using ImgCs.Primitives.Memory;

namespace ImgCs.Codecs.Gif;

internal static partial class GifCodec
{
    /// <summary>NETSCAPE2.0 循环扩展固定 19 字节：0x21 0xFF 0x0B + 11 字节名 + 0x03 0x01 + 2 字节次数 + 0x00。</summary>
    private const int LoopExtensionBytes = 19;

    /// <summary>
    /// 动画产物上界：头 13 + 循环扩展 + 每帧（GCE 8 + 图像描述符 10 + 局部色表 768 + LZW 与子块上界）+ 结束 1。
    /// LZW 输出上界沿用 <see cref="LzwEncoder"/> 的 indices.Length × 2 + 16，子块每 255 字节 1 字节前缀。
    /// </summary>
    internal static long GetAnimationMaxEncodedSize(int canvasWidth, int canvasHeight, int frameCount)
    {
        long pixels = (long)canvasWidth * canvasHeight;
        var lzwBound = pixels * 2 + 16;
        long perFrame = 8 + 10 + 768 + lzwBound + lzwBound / 255 + 2;
        return 13L + LoopExtensionBytes + perFrame * frameCount + 1;
    }

    internal static bool TryEncodeAnimation(
        ReadOnlySpan<AnimationFrame> frames,
        int canvasWidth,
        int canvasHeight,
        in GifAnimationEncodeOptions options,
        Span<byte> destination,
        out EncodeResult result)
    {
        var bound = GetAnimationMaxEncodedSize(canvasWidth, canvasHeight, frames.Length);
        if (bound > int.MaxValue)
        {
            result = EncodeResult.Failure(EncodeError.DimensionTooLarge);
            return false;
        }

        var pixelCount = canvasWidth * canvasHeight;
        var rented = BufferPool.Rent((int)bound);
        var indices = BufferPool.Rent(pixelCount, out var indicesView);
        try
        {
            var position = 0;
            WriteAscii(rented, ref position, "GIF89a");
            rented[position++] = (byte)canvasWidth;
            rented[position++] = (byte)(canvasWidth >> 8);
            rented[position++] = (byte)canvasHeight;
            rented[position++] = (byte)(canvasHeight >> 8);
            rented[position++] = 0; // 无全局颜色表：每帧带局部色表
            rented[position++] = 0; // 背景色索引
            rented[position++] = 0; // 像素纵横比

            // 多帧才写循环扩展；单帧不加无意义块。
            if (frames.Length > 1)
            {
                rented[position++] = 0x21;
                rented[position++] = 0xFF;
                rented[position++] = 0x0B;
                WriteAscii(rented, ref position, "NETSCAPE2.0");
                rented[position++] = 0x03;
                rented[position++] = 0x01;
                rented[position++] = (byte)options.LoopCount;
                rented[position++] = (byte)(options.LoopCount >> 8);
                rented[position++] = 0;
            }

            var previousFrame = ReadOnlySpan<byte>.Empty;
            // TP05/P0-G05：帧差前对前帧做确定性快照（独立缓冲）。调用方多帧共享同一像素缓冲时
            // 直接引用会使帧差恒零（动画冻结在首帧）；快照保证比较的是"上一帧解码状态"而非别名。
            using var snapshotOwner = new PooledBuffer(canvasWidth * canvasHeight * 4);
            var snapshotBuffer = snapshotOwner.View;
            using var rectOwner = new PooledBuffer(canvasWidth * canvasHeight * 4);
            var rectBuffer = rectOwner.View;
            var previousDisposalOffset = -1;
            for (var f = 0; f < frames.Length; f++)
            {
                var frame = frames[f];
                var canvas = frame.Pixels.Span;

                // 帧差（IR-08）：首帧整画布；后续帧只写变化矩形，无变化写 1×1 占位（取画布原点像素）。
                // TP05/D3：差异矩形含「不透明变透明」像素时，透明索引在 disposal=1 下不清上一帧，
                // 透底残留旧色；此时强制整画布回退（正确性优先于体积，D3）。
                int rectX = 0, rectY = 0, rectWidth = canvasWidth, rectHeight = canvasHeight;
                var disposal = 1;
                ReadOnlySpan<byte> rgba = canvas;
                if (f > 0)
                {
                    if (FrameDiff.TryGetChangedRect(previousFrame, canvas, canvasWidth, canvasHeight, out var rect)
                        && !HasOpaqueToTransparent(previousFrame, canvas, canvasWidth, canvasHeight))
                    {
                        rectX = rect.X;
                        rectY = rect.Y;
                        rectWidth = rect.Width;
                        rectHeight = rect.Height;
                        FrameDiff.CopyRect(canvas, canvasWidth, rectX, rectY, rectWidth, rectHeight, rectBuffer);
                        rgba = rectBuffer[..(rectWidth * rectHeight * 4)];
                    }
                    else if (FrameDiff.TryGetChangedRect(previousFrame, canvas, canvasWidth, canvasHeight, out _))
                    {
                        // 透明翻转帧：当前帧写整画布；disposal=2 必须回填到上一帧的 GCE——
                        // 它描述上一帧显示后、当前帧绘制前的画布处置。处置写在当前帧只清下一帧，
                        // 透明像素仍透出上一帧旧色（严格解码器实测的根因，GIF89a §23）。
                        if (previousDisposalOffset >= 0)
                            rented[previousDisposalOffset] = (byte)((2 << 2) | (rented[previousDisposalOffset] & 0x01));
                    }
                    else
                    {
                        rectWidth = 1;
                        rectHeight = 1;
                        rgba = canvas[..4];
                    }
                }

                canvas.CopyTo(snapshotBuffer);
                previousFrame = snapshotBuffer;

                var hasTransparency = false;
                for (var i = 3; i < rgba.Length; i += 4)
                {
                    if (rgba[i] < 128)
                    {
                        hasTransparency = true;
                        break;
                    }
                }

                var maxColors = Math.Clamp(options.PaletteColors, 2, 256);
                var paletteSize = Math.Min(maxColors, hasTransparency ? 255 : 256);
                var palette = Quantizer.Build(
                    rgba, rectWidth, rectHeight, rectWidth * 4, paletteSize, hasTransparency, indicesView, out var usedColors, options.Dither);

                var logicalPaletteSize = 2;
                while (logicalPaletteSize < Math.Max(2, usedColors + (hasTransparency ? 1 : 0))) logicalPaletteSize <<= 1;
                logicalPaletteSize = Math.Min(256, logicalPaletteSize);

                // 图形控制扩展：disposal 按帧（透明翻转帧为 2，其余保留 1），帧差依赖上一帧；
                // 透明索引紧随局部色表末尾。
                rented[position++] = 0x21;
                rented[position++] = 0xF9;
                rented[position++] = 4;
                previousDisposalOffset = position;
                rented[position++] = (byte)((disposal << 2) | (hasTransparency ? 1 : 0));
                var delay = Math.Clamp((frame.DelayMilliseconds + 5) / 10, 0, 65535); // 毫秒 → 1/100 秒
                rented[position++] = (byte)delay;
                rented[position++] = (byte)(delay >> 8);
                rented[position++] = hasTransparency ? (byte)usedColors : (byte)0;
                rented[position++] = 0;

                // 图像描述符：变化矩形 + 局部颜色表。
                rented[position++] = 0x2C;
                rented[position++] = (byte)rectX;
                rented[position++] = (byte)(rectX >> 8);
                rented[position++] = (byte)rectY;
                rented[position++] = (byte)(rectY >> 8);
                rented[position++] = (byte)rectWidth;
                rented[position++] = (byte)(rectWidth >> 8);
                rented[position++] = (byte)rectHeight;
                rented[position++] = (byte)(rectHeight >> 8);
                rented[position++] = (byte)(0x80 | (BitsForSize(logicalPaletteSize) - 1));

                for (var i = 0; i < logicalPaletteSize; i++)
                {
                    var (r, g, b) = i < usedColors ? palette[i] : ((byte)0, (byte)0, (byte)0);
                    rented[position++] = r;
                    rented[position++] = g;
                    rented[position++] = b;
                }

                var lzw = LzwEncoder.Encode(indicesView[..(rectWidth * rectHeight)], 8, out var lzwLength);
                try
                {
                    rented[position++] = 8; // 最小码长
                    position += WriteSubBlocks(rented.AsSpan(position), lzw.AsSpan(0, lzwLength));
                }
                finally
                {
                    BufferPool.Return(lzw);
                }
            }

            rented[position++] = 0x3B;

            if (!EncodeDestinationGuard.Ensure(destination, position, out var bytesWritten, out var error))
            {
                result = new EncodeResult(bytesWritten, error);
                return false;
            }

            rented.AsSpan(0, position).CopyTo(destination);
            result = new EncodeResult(position, EncodeError.None);
            return true;
        }
        finally
        {
            BufferPool.Return(indices);
            BufferPool.Return(rented);
        }
    }

    /// <summary>是否存在「上一帧不透明、当前帧透明（alpha 小于 128）」的像素（量化器透明阈值同口径）。</summary>
    private static bool HasOpaqueToTransparent(ReadOnlySpan<byte> previous, ReadOnlySpan<byte> current, int width, int height)
    {
        for (var i = 3; i < width * height * 4; i += 4)
        {
            if (previous[i] >= 128 && current[i] < 128) return true;
        }

        return false;
    }
}
