// TGA 编码的 RLE 路径与精确长度测量。从 TgaCodec.cs 拆出（file-size 门禁），逻辑未变。
namespace ImgCs.Codecs.Tga;

internal static partial class TgaCodec
{
    private static bool EncodeRle(
        ReadOnlySpan<byte> rgba,
        int width,
        int height,
        int sourceStride,
        int bpp,
        Span<byte> destination,
        int headerSize,
        out int bytesWritten,
        out EncodeError error)
    {
        error = EncodeError.None;
        var position = headerSize;
        var pixelBytes = bpp / 8;

        for (var y = 0; y < height; y++)
        {
            var row = rgba.Slice(y * sourceStride, width * 4);
            var x = 0;
            while (x < width)
            {
                // 统计同像素游程（最多 128）
                var run = 1;
                while (x + run < width && run < 128 && SamePixel(row, x, x + run)) run++;

                if (run >= 2)
                {
                    if (position + 1 + pixelBytes > destination.Length) return TooSmall(RequiredBytes(rgba, width, height, sourceStride, useRle: true, bpp), out bytesWritten, out error);
                    destination[position++] = (byte)(0x80 | (run - 1));
                    position = WritePixel(destination, position, row, x, bpp, ref error);
                    if (error != EncodeError.None) return TooSmall(RequiredBytes(rgba, width, height, sourceStride, useRle: true, bpp), out bytesWritten, out error);
                    x += run;
                }
                else
                {
                    // 原始包：连续不同像素（最多 128）
                    var raw = 1;
                    while (x + raw < width && raw < 128 && !SamePixel(row, x + raw - 1, x + raw)) raw++;
                    if (position + 1 + raw * pixelBytes > destination.Length) return TooSmall(RequiredBytes(rgba, width, height, sourceStride, useRle: true, bpp), out bytesWritten, out error);
                    destination[position++] = (byte)(raw - 1);
                    for (var i = 0; i < raw; i++)
                    {
                        position = WritePixel(destination, position, row, x + i, bpp, ref error);
                        if (error != EncodeError.None) return TooSmall(RequiredBytes(rgba, width, height, sourceStride, useRle: true, bpp), out bytesWritten, out error);
                    }

                    x += raw;
                }
            }
        }

        bytesWritten = position;
        return true;
    }

    /// <summary>
    /// 实际所需字节数（S-9）：非 RLE 为精确长度，RLE 用与 EncodeRle 同一游程扫描只累计长度。
    /// 回填值可直接用于两段式扩容重试，不回填上界。
    /// </summary>
    private static int RequiredBytes(
        ReadOnlySpan<byte> rgba,
        int width,
        int height,
        int sourceStride,
        bool useRle,
        int bpp)
    {
        const int headerSize = 18;
        if (!useRle)
        {
            return headerSize + (width * height * (bpp / 8));
        }

        return headerSize + MeasureRlePayload(rgba, width, height, sourceStride, bpp);
    }

    /// <summary>与 <see cref="EncodeRle"/> 完全同形的游程扫描，只累计输出长度。</summary>
    private static int MeasureRlePayload(ReadOnlySpan<byte> rgba, int width, int height, int sourceStride, int bpp)
    {
        var length = 0;
        var pixelBytes = bpp / 8;
        for (var y = 0; y < height; y++)
        {
            var row = rgba.Slice(y * sourceStride, width * 4);
            var x = 0;
            while (x < width)
            {
                var run = 1;
                while (x + run < width && run < 128 && SamePixel(row, x, x + run)) run++;

                if (run >= 2)
                {
                    length += 1 + pixelBytes;
                    x += run;
                }
                else
                {
                    var raw = 1;
                    while (x + raw < width && raw < 128 && !SamePixel(row, x + raw - 1, x + raw)) raw++;
                    length += 1 + (raw * pixelBytes);
                    x += raw;
                }
            }
        }

        return length;
    }

    private static bool TooSmall(int required, out int backfilled, out EncodeError error)
    {
        // FR-E-04：容量不足时必须回填所需字节数，供两段式调用直接扩容重试。
        backfilled = required;
        error = EncodeError.DestinationTooSmall;
        return false;
    }

    private static int WritePixel(Span<byte> destination, int position, ReadOnlySpan<byte> row, int x, int bpp, ref EncodeError error)
    {
        var value = System.Runtime.CompilerServices.Unsafe.ReadUnaligned<uint>(
            ref System.Runtime.CompilerServices.Unsafe.Add(
                ref System.Runtime.InteropServices.MemoryMarshal.GetReference(row), x * 4));
        // RGBA → BGRA/BGR：只交换 R 与 B 两个字节
        var swapped = (value & 0xFF00FF00u) | ((value & 0x00FF0000u) >> 16) | ((value & 0x000000FFu) << 16);

        if (bpp == 32)
        {
            if (position + 4 > destination.Length) { error = EncodeError.DestinationTooSmall; return position; }
            System.Runtime.CompilerServices.Unsafe.WriteUnaligned(ref destination[position], swapped);
            return position + 4;
        }

        // 24 位：有余量时写满 4 字节（多出的属性字节会被下一像素覆盖），否则退回 3 字节
        if (position + 4 <= destination.Length)
        {
            System.Runtime.CompilerServices.Unsafe.WriteUnaligned(ref destination[position], swapped);
            return position + 3;
        }

        if (position + 3 > destination.Length) { error = EncodeError.DestinationTooSmall; return position; }
        destination[position] = (byte)(value >> 16);
        destination[position + 1] = (byte)(value >> 8);
        destination[position + 2] = (byte)value;
        return position + 3;
    }

    private static bool SamePixel(ReadOnlySpan<byte> row, int a, int b) =>
        System.Runtime.CompilerServices.Unsafe.ReadUnaligned<uint>(
            ref System.Runtime.CompilerServices.Unsafe.Add(
                ref System.Runtime.InteropServices.MemoryMarshal.GetReference(row), a * 4))
        == System.Runtime.CompilerServices.Unsafe.ReadUnaligned<uint>(
            ref System.Runtime.CompilerServices.Unsafe.Add(
                ref System.Runtime.InteropServices.MemoryMarshal.GetReference(row), b * 4));
}
