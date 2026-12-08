// GIF 动画编码（ADR-030）：整画布帧 + 每帧局部调色板，帧间 disposal=2（恢复背景）。
// 输入帧语义与 TryEnumerateFrames 输出对接：Pixels 是已合成到画布的完整 RGBA8。
// 不做帧差与跨帧调色板复用：正确性与往返优先，体积代价登记在 ADR-030。
using ImgCs.Core;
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

            for (var f = 0; f < frames.Length; f++)
            {
                var frame = frames[f];
                var rgba = frame.Pixels.Span;

                var hasTransparency = false;
                for (var y = 0; y < canvasHeight && !hasTransparency; y++)
                {
                    var row = y * canvasWidth * 4;
                    for (var x = 0; x < canvasWidth; x++)
                    {
                        if (rgba[row + x * 4 + 3] < 128)
                        {
                            hasTransparency = true;
                            break;
                        }
                    }
                }

                var maxColors = Math.Clamp(options.PaletteColors, 2, 256);
                var paletteSize = Math.Min(maxColors, hasTransparency ? 255 : 256);
                var palette = Quantizer.Build(
                    rgba, canvasWidth, canvasHeight, canvasWidth * 4, paletteSize, hasTransparency, indicesView, out var usedColors, options.Dither);

                var logicalPaletteSize = 2;
                while (logicalPaletteSize < Math.Max(2, usedColors + (hasTransparency ? 1 : 0))) logicalPaletteSize <<= 1;
                logicalPaletteSize = Math.Min(256, logicalPaletteSize);

                // 图形控制扩展：disposal=2（恢复背景），透明索引紧随局部色表末尾。
                rented[position++] = 0x21;
                rented[position++] = 0xF9;
                rented[position++] = 4;
                rented[position++] = (byte)((2 << 2) | (hasTransparency ? 1 : 0));
                var delay = Math.Clamp((frame.DelayMilliseconds + 5) / 10, 0, 65535); // 毫秒 → 1/100 秒
                rented[position++] = (byte)delay;
                rented[position++] = (byte)(delay >> 8);
                rented[position++] = hasTransparency ? (byte)usedColors : (byte)0;
                rented[position++] = 0;

                // 图像描述符：全画布 + 局部颜色表。
                rented[position++] = 0x2C;
                rented[position++] = 0;
                rented[position++] = 0;
                rented[position++] = 0;
                rented[position++] = 0;
                rented[position++] = (byte)canvasWidth;
                rented[position++] = (byte)(canvasWidth >> 8);
                rented[position++] = (byte)canvasHeight;
                rented[position++] = (byte)(canvasHeight >> 8);
                rented[position++] = (byte)(0x80 | (BitsForSize(logicalPaletteSize) - 1));

                for (var i = 0; i < logicalPaletteSize; i++)
                {
                    var (r, g, b) = i < usedColors ? palette[i] : ((byte)0, (byte)0, (byte)0);
                    rented[position++] = r;
                    rented[position++] = g;
                    rented[position++] = b;
                }

                var lzw = LzwEncoder.Encode(indicesView, 8, out var lzwLength);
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
}
