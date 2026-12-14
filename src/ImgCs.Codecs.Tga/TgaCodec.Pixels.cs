// TGA 像素读取（file-size 门禁拆分）：位深与调色板分支的像素解码。
namespace ImgCs.Codecs.Tga;

internal static partial class TgaCodec
{
    private static bool TryReadPixel(Header header, ReadOnlySpan<byte> source, ReadOnlySpan<byte> colorMap, int colorMapEntryBytes, out (byte R, byte G, byte B, byte A) pixel)
    {
        pixel = default;
        switch (header.ImageType)
        {
            case 1:
            case 9:
            {
                var index = header.BitsPerPixel == 16 ? source[0] | source[1] << 8 : source[0];
                index -= header.ColorMapFirst;
                // 审计修复（2026-12-14）：索引超出声明调色板曾静默填黑，改为数据非法。
                if (index < 0 || index >= header.ColorMapLength) return false;
                var entry = colorMap.Slice(index * colorMapEntryBytes, colorMapEntryBytes);
                pixel = colorMapEntryBytes switch
                {
                    2 => Decode16(entry[0] | entry[1] << 8),
                    4 => (entry[2], entry[1], entry[0], entry[3]),
                    _ => (entry[2], entry[1], entry[0], (byte)255),
                };
                return true;
            }

            case 3:
            case 11:
                pixel = header.BitsPerPixel == 16
                    ? (source[0], source[0], source[0], source[1])
                    : (source[0], source[0], source[0], (byte)255);
                return true;

            default:
                pixel = header.BitsPerPixel switch
                {
                    15 or 16 => Decode16(source[0] | source[1] << 8),
                    24 => (source[2], source[1], source[0], 255),
                    _ => (source[2], source[1], source[0], source[3]),
                };
                return true;
        }
    }

    private static (byte R, byte G, byte B, byte A) Decode16(int value)
    {
        var r = (value >> 10) & 0x1F;
        var g = (value >> 5) & 0x1F;
        var b = value & 0x1F;
        var a = (byte)(((value >> 15) & 1) != 0 ? 255 : 0); // TP20/G24：属性位 1 不透明、0 透明
        return ((byte)((r * 255 + 15) / 31), (byte)((g * 255 + 15) / 31), (byte)((b * 255 + 15) / 31), a);
    }
}
