namespace ImgCs.Imaging;

// 非 4 字节布局的标量重采样内核（ADR-035，IR-06 6c）：Gray8（1 B/px）、Rgb24/Bgr24（3 B/px）。
// 4 字节布局走 Resampler.Row.cs 的 Vector128 内核；两条路径同一 Q16 定点语义。
internal static partial class Resampler
{
    private static void ResampleRowScalar(ReadOnlySpan<byte> source, Span<byte> destination, int destinationWidth, WeightTable table, int bytesPerPixel)
    {
        for (var x = 0; x < destinationWidth; x++)
        {
            var offset = table.Offsets[x];
            var count = table.Counts[x];
            var start = table.Starts[x];
            for (var c = 0; c < bytesPerPixel; c++)
            {
                long sum = 0;
                for (var t = 0; t < count; t++)
                {
                    sum += source[(start + t) * bytesPerPixel + c] * (long)table.Weights[offset + t];
                }

                destination[x * bytesPerPixel + c] = Clamp(sum);
            }
        }
    }

    private static void ResampleColumnWindowScalar(ReadOnlySpan<byte> strip, int stripStride, int windowMask, int width, Span<byte> destinationRow, WeightTable table, int y, int bytesPerPixel)
    {
        var offset = table.Offsets[y];
        var count = table.Counts[y];
        var start = table.Starts[y];
        for (var x = 0; x < width; x++)
        {
            for (var c = 0; c < bytesPerPixel; c++)
            {
                long sum = 0;
                for (var t = 0; t < count; t++)
                {
                    var row = (start + t) & windowMask;
                    sum += strip[row * stripStride + x * bytesPerPixel + c] * (long)table.Weights[offset + t];
                }

                destinationRow[x * bytesPerPixel + c] = Clamp(sum);
            }
        }
    }
}
