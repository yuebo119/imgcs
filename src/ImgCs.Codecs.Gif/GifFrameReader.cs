// GIF 动画帧枚举（ADR-019）：解析全部帧并合成到画布。
// 合成语义按 GIF89a 规范：disposal 0/1（不处置）、2（恢复背景）、3（恢复上一帧）。
using System.Linq;
using ImgCs.Core;
using ImgCs.Primitives.Memory;

namespace ImgCs.Codecs.Gif;

internal static class GifFrameReader
{
    /// <summary>GIF 图形控制扩展的处置方式（GIF89a §23）。</summary>
    private enum Disposal
    {
        Unspecified = 0,
        DoNotDispose = 1,
        RestoreBackground = 2,
        RestorePrevious = 3,
    }

    public static bool TryEnumerate(
        ReadOnlySpan<byte> data,
        ICollection<AnimationFrame> frames,
        out ImageInfo canvasInfo,
        out DecodeError error,
        in DecodeOptions options = default)
    {
        canvasInfo = default;
        error = DecodeError.None;

        // TP08/P1-G08 契约（与 Webp/PngFrameReader 同口径）：枚举失败时回滚本轮新增帧，
        // 调用方不得把部分帧当作结果消费。记录进入时的计数，任意失败出口统一还原。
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
        error = DecodeError.None;

        if (!GifCodec.TryParseHeaderForFrames(data, out var width, out var height, out var paletteOffset, out var paletteLength, out error))
        {
            return false;
        }

        // ADR-019：动画枚举遵守与静态解码相同的尺寸限额（MaxEdge/MaxPixels）。
        if (!options.IsValid(width, height))
        {
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        canvasInfo = new ImageInfo(ImageFormat.Gif, width, height, 8, hasAlpha: true, isInterlaced: false);

        var canvas = new byte[width * height * 4];
        var globalPalette = paletteLength > 0 ? data.Slice(paletteOffset, paletteLength).ToArray() : [];

        var position = paletteOffset + paletteLength;
        var disposal = Disposal.Unspecified;
        var delayMs = 0;
        var transparentIndex = -1;
        byte[]? savedCanvas = null;
        var frameCount = 0;

        while (position < data.Length)
        {
            var block = data[position++];
            if (block == 0x3B) break; // 结束符

            if (block == 0x21) // 扩展块
            {
                if (position >= data.Length) { error = DecodeError.Truncated; return false; }
                var label = data[position++];
                if (label == 0xF9) // 图形控制
                {
                    if (position + 6 > data.Length) { error = DecodeError.Truncated; return false; }
                    if (data[position] != 4) { error = DecodeError.InvalidData; return false; }
                    var flags = data[position + 1];
                    disposal = (Disposal)((flags >> 2) & 0x07);
                    delayMs = (data[position + 2] | (data[position + 3] << 8)) * 10; // 1/100 秒 → 毫秒
                    transparentIndex = (flags & 0x01) != 0 ? data[position + 4] : -1;
                    position += 5;
                    position++; // 块终止符
                    continue;
                }

                if (!SkipSubBlocks(data, ref position, out error)) return false;
                continue;
            }

            if (block != 0x2C) { error = DecodeError.InvalidData; return false; }

            if (position + 9 > data.Length) { error = DecodeError.Truncated; return false; }
            var left = data[position] | (data[position + 1] << 8);
            var top = data[position + 2] | (data[position + 3] << 8);
            var frameWidth = data[position + 4] | (data[position + 5] << 8);
            var frameHeight = data[position + 6] | (data[position + 7] << 8);
            var imageFlags = data[position + 8];
            position += 9;

            var localPalette = globalPalette;
            if ((imageFlags & 0x80) != 0)
            {
                var entries = 1 << ((imageFlags & 0x07) + 1);
                var bytes = entries * 3;
                if (position + bytes > data.Length) { error = DecodeError.Truncated; return false; }
                localPalette = data.Slice(position, bytes).ToArray();
                position += bytes;
            }

            // TP04：帧矩形与画布共用 options 生效上限（默认 1 亿），与 GifCodec.Decode 同口径。
            if (!options.IsValid(frameWidth, frameHeight))
            {
                error = frameWidth <= 0 || frameHeight <= 0 ? DecodeError.InvalidData : DecodeError.DimensionTooLarge;
                return false;
            }

            var framePixels = (long)frameWidth * frameHeight;
            if (framePixels > int.MaxValue)
            {
                error = DecodeError.DimensionTooLarge;
                return false;
            }

            if (position >= data.Length) { error = DecodeError.Truncated; return false; }

            var minCodeSize = data[position++];
            if (minCodeSize is < 2 or > 8) { error = DecodeError.InvalidData; return false; }

            var lzwData = CollectSubBlocks(data, ref position, out var lzwLength, out error);
            if (lzwData is null) return false;

            // disposal = 3 需要在绘制本帧前保存画布快照。
            if (disposal == Disposal.RestorePrevious)
            {
                savedCanvas ??= new byte[canvas.Length];
                canvas.CopyTo(savedCanvas, 0);
            }

            try
            {
                var indices = new byte[(int)framePixels];
                if (!LzwDecoder.TryDecode(lzwData.AsSpan(0, lzwLength), minCodeSize, indices, indices.Length, out error)) return false;

                var interlaced = (imageFlags & 0x40) != 0;
                var rowOrder = interlaced ? BuildInterlacedRows(frameHeight) : null;
                var paletteTable = BuildPaletteTable(localPalette);
                var sourceIndex = 0;

                for (var row = 0; row < frameHeight; row++)
                {
                    var y = top + (rowOrder is null ? row : rowOrder[row]);
                    if (y < 0 || y >= height)
                    {
                        sourceIndex += frameWidth;
                        continue;
                    }

                    var canvasRow = canvas.AsSpan(y * width * 4, width * 4);
                    for (var x = 0; x < frameWidth; x++)
                    {
                        var targetX = left + x;
                        var index = indices[sourceIndex++];
                        if (targetX < 0 || targetX >= width) continue;
                        if (index == transparentIndex) continue; // 透明像素保留画布底色

                        var colorOffset = index * 3;
                        if (colorOffset + 2 >= localPalette.Length) continue;
                        var offset = targetX * 4;
                        canvasRow[offset] = localPalette[colorOffset];
                        canvasRow[offset + 1] = localPalette[colorOffset + 1];
                        canvasRow[offset + 2] = localPalette[colorOffset + 2];
                        canvasRow[offset + 3] = 255;
                    }
                }

                frames.Add(new AnimationFrame(canvas.AsMemory().ToArray(), delayMs, left, top, frameWidth, frameHeight));
                frameCount++;
            }
            finally
            {
                BufferPool.Return(lzwData);
            }

            // 绘制完成后按 disposal 处置画布，为下一帧准备。
            switch (disposal)
            {
                case Disposal.RestoreBackground:
                    ClearRect(canvas, width, height, left, top, frameWidth, frameHeight);
                    break;
                case Disposal.RestorePrevious when savedCanvas is not null:
                    savedCanvas.CopyTo(canvas, 0);
                    break;
            }

            disposal = Disposal.Unspecified;
            transparentIndex = -1;
            delayMs = 0;
        }

        if (frameCount == 0)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        return true;
    }

    private static void ClearRect(byte[] canvas, int canvasWidth, int canvasHeight, int left, int top, int width, int height)
    {
        var x0 = Math.Max(0, left);
        var y0 = Math.Max(0, top);
        var x1 = Math.Min(canvasWidth, left + width);
        var y1 = Math.Min(canvasHeight, top + height);
        if (x1 <= x0 || y1 <= y0) return;

        for (var y = y0; y < y1; y++)
        {
            canvas.AsSpan(y * canvasWidth * 4 + x0 * 4, (x1 - x0) * 4).Clear();
        }
    }

    private static int[] BuildInterlacedRows(int height)
    {
        var rows = new int[height];
        var index = 0;
        // GIF 交错：4 个 pass，起始行与步长分别为 (0,8)、(4,8)、(2,4)、(1,2)
        foreach (var (start, step) in new[] { (0, 8), (4, 8), (2, 4), (1, 2) })
        {
            for (var y = start; y < height; y += step) rows[index++] = y;
        }

        return rows;
    }

    private static uint[] BuildPaletteTable(byte[] palette)
    {
        var table = new uint[256];
        var entries = palette.Length / 3;
        for (var i = 0; i < entries; i++)
        {
            // 小端 RGBA 布局：R 在最低字节。
            table[i] = (uint)(palette[i * 3] | (palette[i * 3 + 1] << 8) | (palette[i * 3 + 2] << 16) | (255u << 24));
        }

        return table;
    }

    /// <summary>
    /// 轻量动画信息（ADR-032）：只扫块头，不解 LZW。帧数 = 图像描述符个数；
    /// 循环次数读 NETSCAPE2.0 应用扩展，缺省 0；静态图返回 1 帧。
    /// </summary>
    public static bool TryReadAnimationInfo(ReadOnlySpan<byte> data, out AnimationInfo info, out DecodeError error)
    {
        info = default;
        if (!GifCodec.TryParseHeaderForFrames(data, out var width, out var height, out var paletteOffset, out var paletteLength, out error))
        {
            return false;
        }

        var loopCount = 0;
        var frameCount = 0;
        var position = paletteOffset + paletteLength;
        while (true)
        {
            if (position >= data.Length) { error = DecodeError.Truncated; return false; }
            var block = data[position++];
            if (block == 0x3B) break;

            if (block == 0x21)
            {
                if (position >= data.Length) { error = DecodeError.Truncated; return false; }
                var label = data[position++];
                if (label == 0xFF &&
                    position < data.Length &&
                    data[position] == 11 &&
                    position + 12 <= data.Length &&
                    data.Slice(position + 1, 11).SequenceEqual("NETSCAPE2.0"u8))
                {
                    // 应用扩展：首块是 11 字节标识，随后是循环子块 [size][0x01][loopLo][loopHi]。
                    var scan = position + 12;
                    while (scan < data.Length)
                    {
                        var size = data[scan++];
                        if (size == 0) break;
                        if (scan + size > data.Length) { error = DecodeError.Truncated; return false; }
                        if (size >= 3 && data[scan] == 0x01)
                        {
                            loopCount = data[scan + 1] | data[scan + 2] << 8;
                        }

                        scan += size;
                    }

                    if (scan >= data.Length) { error = DecodeError.Truncated; return false; }
                    position = scan;
                    continue;
                }

                if (!SkipSubBlocks(data, ref position, out error)) return false;
                continue;
            }

            if (block != 0x2C) { error = DecodeError.InvalidData; return false; }

            // 图像描述符：left/top/width/height/packed 共 9 字节。
            if (position + 9 > data.Length) { error = DecodeError.Truncated; return false; }
            var packed = data[position + 8];
            position += 9;
            if ((packed & 0x80) != 0)
            {
                position += 3 * (1 << ((packed & 0x07) + 1));
                if (position > data.Length) { error = DecodeError.Truncated; return false; }
            }

            if (position >= data.Length) { error = DecodeError.Truncated; return false; }
            position++; // LZW 最小码长
            if (!SkipSubBlocks(data, ref position, out error)) return false;
            frameCount++;
        }

        if (frameCount == 0) { error = DecodeError.InvalidData; return false; }

        info = new AnimationInfo(ImageFormat.Gif, width, height, frameCount, loopCount);
        error = DecodeError.None;
        return true;
    }

    private static bool SkipSubBlocks(ReadOnlySpan<byte> data, ref int position, out DecodeError error)
    {
        error = DecodeError.None;
        while (position < data.Length)
        {
            var size = data[position++];
            if (size == 0) return true;
            position += size;
        }

        error = DecodeError.Truncated;
        return false;
    }

    private static byte[]? CollectSubBlocks(ReadOnlySpan<byte> data, ref int position, out int length, out DecodeError error)
    {
        length = 0;
        error = DecodeError.None;
        var total = 0;
        var scan = position;
        while (scan < data.Length)
        {
            var size = data[scan++];
            if (size == 0) break;
            total += size;
            scan += size;
        }

        if (scan > data.Length) { error = DecodeError.Truncated; return null; }
        if (total == 0) { error = DecodeError.InvalidData; return null; }

        var buffer = BufferPool.Rent(total);
        var offset = 0;
        while (position < data.Length)
        {
            var size = data[position++];
            if (size == 0) break;
            data.Slice(position, size).CopyTo(buffer.AsSpan(offset));
            offset += size;
            position += size;
        }

        length = total;
        return buffer;
    }
}
