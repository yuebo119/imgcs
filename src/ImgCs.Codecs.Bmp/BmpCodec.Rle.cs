// BMP RLE4/RLE8 解码与调色板写出。从 BmpCodec.cs 拆出（file-size 门禁），逻辑未变。
namespace ImgCs.Codecs.Bmp;

internal static partial class BmpCodec
{
    private static void WritePaletteColor(ReadOnlySpan<byte> data, Header header, int index, Span<byte> row, int x)
    {
        if (index < header.PaletteCount)
        {
            var offset = header.PaletteOffset + index * header.PaletteEntrySize;
            row[x * 4] = data[offset + 2];
            row[x * 4 + 1] = data[offset + 1];
            row[x * 4 + 2] = data[offset];
            row[x * 4 + 3] = 255;
        }
        else
        {
            row[x * 4] = 0;
            row[x * 4 + 1] = 0;
            row[x * 4 + 2] = 0;
            row[x * 4 + 3] = 255;
        }
    }

    private static bool DecodeRle8(ReadOnlySpan<byte> data, Header header, Span<byte> destination, int stride, out DecodeError error)
    {
        error = DecodeError.None;
        // RLE 可在位图结束码处提前结束，也可用增量码跳过块：先清零目标，
        // 保证未覆盖像素是确定值（否则 DecodeAllocate 的未初始化数组泄露堆残留，P0-B01）。
        destination[..(stride * header.Height)].Clear();
        var position = header.PixelOffset;
        var x = 0;
        var y = header.TopDown ? 0 : header.Height - 1;

        // 只按数据长度推进：行写满或 y 越界后继续扫描，直到消费「位图结束」转义码（00 01）。
        while (position + 1 < data.Length)
        {
            var count = data[position++];
            var value = data[position++];

            if (count > 0)
            {
                if (y >= 0 && y < header.Height)
                {
                    var row = destination.Slice(y * stride, header.Width * 4);
                    for (var i = 0; i < count && x < header.Width; i++)
                    {
                        WritePaletteColor(data, header, value, row, x++);
                    }
                }

                continue;
            }

            // 转义码
            switch (value)
            {
                case 0: // 行结束
                    x = 0;
                    y += header.TopDown ? 1 : -1;
                    break;

                case 1: // 位图结束
                    return true;

                case 2: // 增量
                    if (position + 1 >= data.Length) { error = DecodeError.Truncated; return false; }
                    x += data[position++];
                    y += header.TopDown ? data[position++] : -data[position++];
                    break;

                default:
                {
                    var run = value;
                    if (position + run > data.Length) { error = DecodeError.Truncated; return false; }
                    if (y >= 0 && y < header.Height)
                    {
                        var row = destination.Slice(y * stride, header.Width * 4);
                        for (var i = 0; i < run && x < header.Width; i++)
                        {
                            WritePaletteColor(data, header, data[position + i], row, x++);
                        }
                    }

                    position += run;
                    if ((run & 1) != 0 && position < data.Length) position++; // 绝对模式按 2 字节对齐
                    break;
                }
            }
        }

        // 规范要求以「位图结束」转义码（00 01）收尾；数据耗尽而未遇结束码属截断。
        error = DecodeError.Truncated;
        return false;
    }

    private static bool DecodeRle4(ReadOnlySpan<byte> data, Header header, Span<byte> destination, int stride, out DecodeError error)
    {
        error = DecodeError.None;
        // 同 DecodeRle8：提前结束或跳过块时，未覆盖像素必须是确定值。
        destination[..(stride * header.Height)].Clear();
        var position = header.PixelOffset;
        var x = 0;
        var y = header.TopDown ? 0 : header.Height - 1;

        // 同 RLE8：按数据推进直到消费「位图结束」转义码；y 越界只停止写像素。
        while (position + 1 < data.Length)
        {
            var count = data[position++];
            var value = data[position++];

            if (count > 0)
            {
                if (y >= 0 && y < header.Height)
                {
                    var row = destination.Slice(y * stride, header.Width * 4);
                    for (var i = 0; i < count && x < header.Width; i++)
                    {
                        var index = (i & 1) == 0 ? value >> 4 : value & 0x0F;
                        WritePaletteColor(data, header, index, row, x++);
                    }
                }

                continue;
            }

            switch (value)
            {
                case 0:
                    x = 0;
                    y += header.TopDown ? 1 : -1;
                    break;

                case 1:
                    return true;

                case 2:
                    if (position + 1 >= data.Length) { error = DecodeError.Truncated; return false; }
                    x += data[position++];
                    y += header.TopDown ? data[position++] : -data[position++];
                    break;

                default:
                {
                    var nibbles = value;
                    var bytes = (nibbles + 1) / 2;
                    if (position + bytes > data.Length) { error = DecodeError.Truncated; return false; }
                    if (y >= 0 && y < header.Height)
                    {
                        var row = destination.Slice(y * stride, header.Width * 4);
                        for (var i = 0; i < nibbles && x < header.Width; i++)
                        {
                            var packed = data[position + i / 2];
                            var index = (i & 1) == 0 ? packed >> 4 : packed & 0x0F;
                            WritePaletteColor(data, header, index, row, x++);
                        }
                    }

                    position += bytes;
                    if ((bytes & 1) != 0 && position < data.Length) position++;
                    break;
                }
            }
        }

        // 同 RLE8：未遇「位图结束」转义码即截断。
        error = DecodeError.Truncated;
        return false;
    }
}
