// JPEG 编码的量化表/标记写出辅助（file-size 门禁拆分）：自然序与 zigzag 序转换、DQT 缩放、标记写出。
namespace ImgCs.Codecs.Jpeg;

internal static partial class JpegEncoder
{
    /// <summary>自然顺序 → zigzag 顺序（DQT 载荷与量化索引都用 zigzag 序）。</summary>
    private static byte[] ToZigZagOrder(byte[] natural)
    {
        var result = new byte[64];
        for (var zigzag = 0; zigzag < 64; zigzag++) result[zigzag] = natural[ZigZag.ToNatural[zigzag]];
        return result;
    }

    private static byte[] ScaleQuantTable(byte[] table, int quality)
    {
        var scale = quality < 50 ? 5000 / quality : 200 - quality * 2;
        var result = new byte[64];
        for (var i = 0; i < 64; i++)
        {
            var value = (table[i] * scale + 50) / 100;
            result[i] = (byte)Math.Clamp(value, 1, 255);
        }

        return result;
    }

    private static void WriteHuffmanTable(Span<byte> buffer, ref int position, byte tableClass, byte[] counts, byte[] values)
    {
        buffer[position++] = tableClass;
        foreach (var count in counts) buffer[position++] = count;
        foreach (var value in values) buffer[position++] = value;
    }

    private static void WriteMarker(Span<byte> buffer, ref int position, byte marker)
    {
        buffer[position++] = 0xFF;
        buffer[position++] = marker;
    }

    private static void WriteUInt16BigEndian(Span<byte> buffer, ref int position, ushort value)
    {
        buffer[position++] = (byte)(value >> 8);
        buffer[position++] = (byte)value;
    }
}
