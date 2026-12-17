// GIF 解析：头与全局调色板、首帧透明/交错标记、子块遍历、调色板查表与交错行序。
using ImgCs.Core;
using ImgCs.Primitives.Memory;

namespace ImgCs.Codecs.Gif;

internal static partial class GifCodec
{
    private static bool TryParseHeader(ReadOnlySpan<byte> data, out Header header, out DecodeError error)
    {
        header = default;
        error = DecodeError.None;

        if (data.Length < 13)
        {
            error = DecodeError.Truncated;
            return false;
        }

        if (!(data[..6].SequenceEqual("GIF87a"u8) || data[..6].SequenceEqual("GIF89a"u8)))
        {
            error = DecodeError.InvalidSignature;
            return false;
        }

        var width = data[6] | data[7] << 8;
        var height = data[8] | data[9] << 8;
        if (width <= 0 || height <= 0) { error = DecodeError.InvalidData; return false; }
        if (!ImageSizeLimits.IsValidAboveDefault(width, height)) { error = DecodeError.DimensionTooLarge; return false; }

        var packed = data[10];
        var paletteOffset = 13;
        var paletteLength = 0;
        var hasTransparency = false;
        var isInterlaced = false;

        var position = 13;
        if ((packed & 0x80) != 0)
        {
            var entries = 1 << ((packed & 0x07) + 1);
            var bytes = entries * 3;
            if (position + bytes > data.Length) { error = DecodeError.Truncated; return false; }
            paletteLength = bytes;
            position += bytes;
        }

        // 扫描扩展块以确定首帧是否带透明索引（TryReadInfo 需要报告）。
        // ADR-037：流式 Identify 的前缀可能止于块中间，未到达描述符/结束标记时按截断处理。
        var scan = position;
        var complete = false;
        while (scan < data.Length)
        {
            var block = data[scan];
            if (block == 0x3B)
            {
                complete = true;
                break;
            }

            if (block == 0x2C)
            {
                if (scan + 10 > data.Length) { error = DecodeError.Truncated; return false; }
                isInterlaced = (data[scan + 9] & 0x40) != 0;
                complete = true;
                break;
            }

            if (block != 0x21)
            {
                complete = true;
                break;
            }

            if (scan + 2 > data.Length) { error = DecodeError.Truncated; return false; }
            var label = data[scan + 1];
            scan += 2;
            if (label == 0xF9 && scan + 4 < data.Length && data[scan] == 4)
            {
                hasTransparency = (data[scan + 1] & 0x01) != 0;
                complete = true;
                break;
            }

            // 跳过子块
            var blockDone = false;
            while (scan < data.Length)
            {
                var size = data[scan++];
                if (size == 0)
                {
                    blockDone = true;
                    break;
                }

                if (scan + size > data.Length) { error = DecodeError.Truncated; return false; }
                scan += size;
            }

            if (!blockDone) { error = DecodeError.Truncated; return false; }
        }

        // 只有文件头、没有任何块（scan == position）保留既有语义：头解析成功，整图解码阶段报 Incomplete。
        if (!complete && scan != position) { error = DecodeError.Truncated; return false; }

        header = new Header(width, height, paletteOffset, paletteLength, hasTransparency, isInterlaced);
        return true;
    }

    /// <summary>
    /// 只读画布尺寸与全局调色板位置，供动画帧枚举（ADR-019）使用。
    /// 不做首帧扫描——帧枚举自己会遍历全部块。
    /// </summary>
    internal static bool TryParseHeaderForFrames(
        ReadOnlySpan<byte> data,
        out int width,
        out int height,
        out int paletteOffset,
        out int paletteLength,
        out int backgroundIndex,
        out DecodeError error)
    {
        width = 0;
        height = 0;
        paletteOffset = 0;
        paletteLength = 0;
        backgroundIndex = 0;
        error = DecodeError.None;

        if (data.Length < 13)
        {
            error = DecodeError.Truncated;
            return false;
        }

        if (!(data[..6].SequenceEqual("GIF87a"u8) || data[..6].SequenceEqual("GIF89a"u8)))
        {
            error = DecodeError.InvalidSignature;
            return false;
        }

        width = data[6] | (data[7] << 8);
        height = data[8] | (data[9] << 8);
        if (width <= 0 || height <= 0)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        if (!ImageSizeLimits.IsValidAboveDefault(width, height))
        {
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        var packed = data[10];
        backgroundIndex = data[11];
        paletteOffset = 13;
        if ((packed & 0x80) != 0)
        {
            var entries = 1 << ((packed & 0x07) + 1);
            var bytes = entries * 3;
            if (paletteOffset + bytes > data.Length)
            {
                error = DecodeError.Truncated;
                return false;
            }

            paletteLength = bytes;
        }

        return true;
    }

    /// <summary>调色板查表：256 项 × 4 字节（RGBA），一次 32 位写替代逐通道取调色板。
    /// 调色板项不足的索引写全零（与标量路径「跳过该像素保留画布底色」的语义一致，画布底色为透明全零）。</summary>
    private static byte[] BuildPaletteTable(ReadOnlySpan<byte> palette)
    {
        var table = new byte[256 * 4];
        for (var i = 0; i < 256; i++)
        {
            var entry = i * 4;
            if ((i * 3 + 2) < palette.Length)
            {
                table[entry] = palette[i * 3];
                table[entry + 1] = palette[i * 3 + 1];
                table[entry + 2] = palette[i * 3 + 2];
                table[entry + 3] = 255;
            }
        }

        return table;
    }

    private static int[] InterlacedRows(int height)
    {
        var order = new int[height];
        var index = 0;
        foreach (var (start, step) in new[] { (0, 8), (4, 8), (2, 4), (1, 2) })
        {
            for (var y = start; y < height; y += step) order[index++] = y;
        }

        return order;
    }

    private static bool SkipSubBlocks(ReadOnlySpan<byte> data, ref int position, out DecodeError error)
    {
        error = DecodeError.None;
        while (position < data.Length)
        {
            var size = data[position++];
            if (size == 0) return true;
            if (position + size > data.Length) { error = DecodeError.Truncated; return false; }
            position += size;
        }

        error = DecodeError.Truncated;
        return false;
    }

    /// <summary>收集 LZW 子块数据：池租借返回，<paramref name="length"/> 为有效字节数，调用方负责归还。
    /// 旧实现末尾再 ToArray 复制一份精确数组（整段压缩数据 0.8 B/px），此处直接交回池缓冲。</summary>
    private static byte[]? CollectSubBlocks(ReadOnlySpan<byte> data, ref int position, out int length, out DecodeError error)
    {
        error = DecodeError.None;
        length = 0;
        var total = 0;
        var scan = position;
        while (true)
        {
            if (scan >= data.Length) { error = DecodeError.Truncated; return null; }
            var size = data[scan++];
            if (size == 0) break;
            if (scan + size > data.Length) { error = DecodeError.Truncated; return null; }
            total += size;
            scan += size;
        }

        var buffer = BufferPool.Rent(Math.Max(1, total));
        var offset = 0;
        while (true)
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
