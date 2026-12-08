namespace ImgCs.Codecs.Gif;

// Floyd-Steinberg 抖动映射（ADR-035，IR-17）：误差按 7/16、3/16、5/16、1/16 扩散到
// 右、左下、下、右下；透明像素不参与扩散。仅在显式开启 Dither 时使用。
internal static partial class Quantizer
{
    private static void MapWithDither(
        ReadOnlySpan<byte> rgba,
        int width,
        int height,
        int stride,
        (byte R, byte G, byte B)[] palette,
        bool transparency,
        Span<byte> indices)
    {
        var current = new int[width * 3];
        var next = new int[width * 3];
        for (var y = 0; y < height; y++)
        {
            Array.Clear(next);
            var row = rgba.Slice(y * stride, width * 4);
            for (var x = 0; x < width; x++)
            {
                var offset = x * 4;
                if (transparency && row[offset + 3] < 128)
                {
                    indices[y * width + x] = (byte)palette.Length;
                    continue;
                }

                var r = ClampToByte(row[offset] + current[x * 3]);
                var g = ClampToByte(row[offset + 1] + current[x * 3 + 1]);
                var b = ClampToByte(row[offset + 2] + current[x * 3 + 2]);
                var nearest = Nearest(palette, r, g, b);
                indices[y * width + x] = (byte)nearest;

                var errorR = r - palette[nearest].R;
                var errorG = g - palette[nearest].G;
                var errorB = b - palette[nearest].B;
                if (x + 1 < width)
                {
                    current[(x + 1) * 3] += errorR * 7 / 16;
                    current[(x + 1) * 3 + 1] += errorG * 7 / 16;
                    current[(x + 1) * 3 + 2] += errorB * 7 / 16;
                }

                if (y + 1 < height)
                {
                    if (x > 0)
                    {
                        next[(x - 1) * 3] += errorR * 3 / 16;
                        next[(x - 1) * 3 + 1] += errorG * 3 / 16;
                        next[(x - 1) * 3 + 2] += errorB * 3 / 16;
                    }

                    next[x * 3] += errorR * 5 / 16;
                    next[x * 3 + 1] += errorG * 5 / 16;
                    next[x * 3 + 2] += errorB * 5 / 16;
                    if (x + 1 < width)
                    {
                        next[(x + 1) * 3] += errorR / 16;
                        next[(x + 1) * 3 + 1] += errorG / 16;
                        next[(x + 1) * 3 + 2] += errorB / 16;
                    }
                }
            }

            (current, next) = (next, current);
        }
    }

    private static byte ClampToByte(int value) => value < 0 ? (byte)0 : value > 255 ? (byte)255 : (byte)value;
}
