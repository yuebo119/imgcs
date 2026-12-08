// PNG 16 位编码的行组装（ADR-035，IR-11）：小端源样本转大端行。
namespace ImgCs.Codecs.Png;

internal static partial class PngCodec
{
    private static ChosenFormat ChooseColorType16(PixelFormat sourceFormat, PngEncodeOptions options)
    {
        var colorType = sourceFormat switch
        {
            PixelFormat.Gray16 => 0,
            PixelFormat.Rgb48 => 2,
            PixelFormat.Rgba64 => 6,
            _ => -1,
        };
        if (colorType < 0 || options.PaletteColors is >= 2 and <= 256) return new ChosenFormat(-1, 8, null, null, null);
        return new ChosenFormat(colorType, 16, null, null, null);
    }

    private static void BuildRow16(ReadOnlySpan<byte> source, ChosenFormat format, int width, Span<byte> row, PixelFormat sourceFormat)
    {
        var sourceBpp = ImgCs.Primitives.Pixels.PixelFormatInfo.BytesPerPixel(sourceFormat);
        for (var x = 0; x < width; x++)
        {
            var s = x * sourceBpp;
            ushort r, g, b, a;
            switch (sourceFormat)
            {
                case PixelFormat.Rgba64:
                    r = ReadLittleEndian(source, s);
                    g = ReadLittleEndian(source, s + 2);
                    b = ReadLittleEndian(source, s + 4);
                    a = ReadLittleEndian(source, s + 6);
                    break;

                case PixelFormat.Rgb48:
                    r = ReadLittleEndian(source, s);
                    g = ReadLittleEndian(source, s + 2);
                    b = ReadLittleEndian(source, s + 4);
                    a = 65535;
                    break;

                default: // Gray16
                    r = ReadLittleEndian(source, s);
                    g = r;
                    b = r;
                    a = 65535;
                    break;
            }

            switch (format.ColorType)
            {
                case 0:
                    WriteBigEndian(row, x * 2, r);
                    break;

                case 2:
                    WriteBigEndian(row, x * 6, r);
                    WriteBigEndian(row, x * 6 + 2, g);
                    WriteBigEndian(row, x * 6 + 4, b);
                    break;

                default: // RGBA
                    WriteBigEndian(row, x * 8, r);
                    WriteBigEndian(row, x * 8 + 2, g);
                    WriteBigEndian(row, x * 8 + 4, b);
                    WriteBigEndian(row, x * 8 + 6, a);
                    break;
            }
        }
    }

    private static ushort ReadLittleEndian(ReadOnlySpan<byte> data, int offset) =>
        (ushort)(data[offset] | data[offset + 1] << 8);

    private static void WriteBigEndian(Span<byte> target, int offset, ushort value)
    {
        target[offset] = (byte)(value >> 8);
        target[offset + 1] = (byte)value;
    }
}
