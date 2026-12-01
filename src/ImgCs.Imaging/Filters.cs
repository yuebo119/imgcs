namespace ImgCs.Imaging;

/// <summary>
/// 逐像素 RGBA8 滤镜最小集。所有函数保持 alpha 不变，RGB 按整数运算后钳位；
/// 调用方保证 stride 与尺寸已校验（由 <see cref="ImageOps"/> 负责）。
/// </summary>
internal static class Filters
{
    public static void Grayscale(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height)
    {
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * 4);
            var target = destination.Slice(y * destinationStride, width * 4);
            for (var x = 0; x < width; x++)
            {
                var p = x * 4;
                var luma = Luma(row[p], row[p + 1], row[p + 2]);
                target[p] = luma;
                target[p + 1] = luma;
                target[p + 2] = luma;
                target[p + 3] = row[p + 3];
            }
        }
    }

    public static void Invert(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height)
    {
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * 4);
            var target = destination.Slice(y * destinationStride, width * 4);
            for (var x = 0; x < width; x++)
            {
                var p = x * 4;
                target[p] = (byte)(255 - row[p]);
                target[p + 1] = (byte)(255 - row[p + 1]);
                target[p + 2] = (byte)(255 - row[p + 2]);
                target[p + 3] = row[p + 3];
            }
        }
    }

    public static void Brightness(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height, int percent)
    {
        var offset = percent * 255 / 100;
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * 4);
            var target = destination.Slice(y * destinationStride, width * 4);
            for (var x = 0; x < width; x++)
            {
                var p = x * 4;
                target[p] = Clamp(row[p] + offset);
                target[p + 1] = Clamp(row[p + 1] + offset);
                target[p + 2] = Clamp(row[p + 2] + offset);
                target[p + 3] = row[p + 3];
            }
        }
    }

    public static void Contrast(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height, int percent)
    {
        var factor = 100 + percent;
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * 4);
            var target = destination.Slice(y * destinationStride, width * 4);
            for (var x = 0; x < width; x++)
            {
                var p = x * 4;
                target[p] = Clamp(128 + (row[p] - 128) * factor / 100);
                target[p + 1] = Clamp(128 + (row[p + 1] - 128) * factor / 100);
                target[p + 2] = Clamp(128 + (row[p + 2] - 128) * factor / 100);
                target[p + 3] = row[p + 3];
            }
        }
    }

    public static void Saturation(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height, int percent)
    {
        var factor = 100 + percent;
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * 4);
            var target = destination.Slice(y * destinationStride, width * 4);
            for (var x = 0; x < width; x++)
            {
                var p = x * 4;
                var gray = Luma(row[p], row[p + 1], row[p + 2]);
                target[p] = Clamp(gray + (row[p] - gray) * factor / 100);
                target[p + 1] = Clamp(gray + (row[p + 1] - gray) * factor / 100);
                target[p + 2] = Clamp(gray + (row[p + 2] - gray) * factor / 100);
                target[p + 3] = row[p + 3];
            }
        }
    }

    public static void Gamma(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height, double gamma)
    {
        Span<byte> lut = stackalloc byte[256];
        var inverse = 1.0 / gamma;
        for (var value = 0; value < 256; value++)
        {
            lut[value] = Clamp((int)Math.Round(255.0 * Math.Pow(value / 255.0, inverse)));
        }

        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * 4);
            var target = destination.Slice(y * destinationStride, width * 4);
            for (var x = 0; x < width; x++)
            {
                var p = x * 4;
                target[p] = lut[row[p]];
                target[p + 1] = lut[row[p + 1]];
                target[p + 2] = lut[row[p + 2]];
                target[p + 3] = row[p + 3];
            }
        }
    }

    public static void Sepia(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height)
    {
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * 4);
            var target = destination.Slice(y * destinationStride, width * 4);
            for (var x = 0; x < width; x++)
            {
                var p = x * 4;
                int r = row[p], g = row[p + 1], b = row[p + 2];
                target[p] = Clamp((393 * r + 769 * g + 189 * b) >> 10);
                target[p + 1] = Clamp((349 * r + 686 * g + 168 * b) >> 10);
                target[p + 2] = Clamp((272 * r + 534 * g + 131 * b) >> 10);
                target[p + 3] = row[p + 3];
            }
        }
    }

    /// <summary>BT.601 亮度整数近似：(299R + 587G + 114B + 500) / 1000。</summary>
    private static byte Luma(byte r, byte g, byte b) => (byte)((299 * r + 587 * g + 114 * b + 500) / 1000);

    private static byte Clamp(int value) => value <= 0 ? (byte)0 : value >= 255 ? (byte)255 : (byte)value;
}
