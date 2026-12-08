using ImgCs.Primitives.Memory;

namespace ImgCs.Imaging;

// alpha 预乘缩放（ADR-035，IR-04）：源行预乘 → 两趟重采样 → 目标行反预乘。
// 默认路径不进入本文件；开启时透明边缘不渗入背景色，全透明像素颜色归零。
internal static partial class Resampler
{
    private static bool TryResizePremultiplied(
        ReadOnlySpan<byte> source,
        int sourceWidth,
        int sourceHeight,
        int sourceStride,
        Span<byte> destination,
        int destinationWidth,
        int destinationHeight,
        int destinationStride,
        ResamplerKind kind,
        out ProcessingError error)
    {
        if (kind == ResamplerKind.Nearest)
        {
            ResizeNearestPremultiplied(source, sourceWidth, sourceHeight, sourceStride, destination, destinationWidth, destinationHeight, destinationStride);
            error = ProcessingError.None;
            return true;
        }

        var tableX = GetTable(sourceWidth, destinationWidth, kind);
        var tableY = GetTable(sourceHeight, destinationHeight, kind);
        var maxCount = 0;
        for (var i = 0; i < destinationHeight; i++)
        {
            if (tableY.Counts[i] > maxCount) maxCount = tableY.Counts[i];
        }

        var windowSize = 1;
        while (windowSize < maxCount) windowSize <<= 1;
        var windowMask = windowSize - 1;
        var stripStride = destinationWidth * 4;
        using var stripOwner = new PooledBuffer(windowSize * stripStride);
        var strip = stripOwner.View;
        using var premultiplyOwner = new PooledBuffer(sourceWidth * 4);
        var premultiplied = premultiplyOwner.View[..(sourceWidth * 4)];
        var generated = 0;
        for (var y = 0; y < destinationHeight; y++)
        {
            var required = tableY.Starts[y] + tableY.Counts[y];
            while (generated < required)
            {
                var sourceRow = source.Slice(generated * sourceStride, sourceWidth * 4);
                var targetRow = strip.Slice((generated & windowMask) * stripStride, stripStride);
                PremultiplyRow(sourceRow, premultiplied, sourceWidth);
                ResampleRow(premultiplied, targetRow, destinationWidth, tableX);
                generated++;
            }

            var destinationRow = destination.Slice(y * destinationStride, destinationWidth * 4);
            ResampleColumnWindow(strip, stripStride, windowMask, destinationWidth, destinationRow, tableY, y);
            UnpremultiplyRow(destinationRow, destinationWidth);
        }

        error = ProcessingError.None;
        return true;
    }

    private static void ResizeNearestPremultiplied(
        ReadOnlySpan<byte> source,
        int sourceWidth,
        int sourceHeight,
        int sourceStride,
        Span<byte> destination,
        int destinationWidth,
        int destinationHeight,
        int destinationStride)
    {
        var scaleX = (double)sourceWidth / destinationWidth;
        var scaleY = (double)sourceHeight / destinationHeight;
        for (var y = 0; y < destinationHeight; y++)
        {
            var sourceY = Math.Min(sourceHeight - 1, (int)((y + 0.5) * scaleY));
            var sourceRow = source.Slice(sourceY * sourceStride, sourceWidth * 4);
            var destinationRow = destination.Slice(y * destinationStride, destinationWidth * 4);
            for (var x = 0; x < destinationWidth; x++)
            {
                var sourceX = Math.Min(sourceWidth - 1, (int)((x + 0.5) * scaleX));
                var offset = sourceX * 4;
                var alpha = sourceRow[offset + 3];
                destinationRow[x * 4] = (byte)((sourceRow[offset] * alpha + 127) / 255);
                destinationRow[x * 4 + 1] = (byte)((sourceRow[offset + 1] * alpha + 127) / 255);
                destinationRow[x * 4 + 2] = (byte)((sourceRow[offset + 2] * alpha + 127) / 255);
                destinationRow[x * 4 + 3] = alpha;
            }

            UnpremultiplyRow(destinationRow, destinationWidth);
        }
    }

    /// <summary>源行预乘：<c>c' = (c × a + 127) / 255</c>，四舍五入。</summary>
    private static void PremultiplyRow(ReadOnlySpan<byte> source, Span<byte> destination, int pixelCount)
    {
        for (var x = 0; x < pixelCount; x++)
        {
            var offset = x * 4;
            var alpha = source[offset + 3];
            destination[offset] = (byte)((source[offset] * alpha + 127) / 255);
            destination[offset + 1] = (byte)((source[offset + 1] * alpha + 127) / 255);
            destination[offset + 2] = (byte)((source[offset + 2] * alpha + 127) / 255);
            destination[offset + 3] = alpha;
        }
    }

    /// <summary>目标行反预乘：<c>c = clamp((c' × 255 + a/2) / a)</c>；a=0 时颜色归零。</summary>
    private static void UnpremultiplyRow(Span<byte> row, int pixelCount)
    {
        for (var x = 0; x < pixelCount; x++)
        {
            var offset = x * 4;
            var alpha = row[offset + 3];
            if (alpha == 0)
            {
                row[offset] = 0;
                row[offset + 1] = 0;
                row[offset + 2] = 0;
                continue;
            }

            row[offset] = ClampToByte((row[offset] * 255 + (alpha / 2)) / alpha);
            row[offset + 1] = ClampToByte((row[offset + 1] * 255 + (alpha / 2)) / alpha);
            row[offset + 2] = ClampToByte((row[offset + 2] * 255 + (alpha / 2)) / alpha);
        }
    }

    private static byte ClampToByte(int value) => value <= 0 ? (byte)0 : value >= 255 ? (byte)255 : (byte)value;
}
