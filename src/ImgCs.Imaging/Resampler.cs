using ImgCs.Primitives.Memory;

namespace ImgCs.Imaging;

/// <summary>
/// 分离式两趟重采样：先水平到中间行集合，再垂直到目标。权重 Q16 定点，
/// 像素累加全整数；权重表按 (源尺寸,目标尺寸,采样器) 缓存，热路径不重复计算。
/// </summary>
internal static class Resampler
{
    private const int MaxPixelCount = 100_000_000;
    private const int MaxCachedTables = 64;

    private static readonly Dictionary<(int Source, int Destination, ResamplerKind Kind), WeightTable> TableCache = new();
    private static readonly object TableLock = new();

    public static bool TryResize(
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
        if (!Validate(source, sourceWidth, sourceHeight, sourceStride, out error))
        {
            return false;
        }

        if (!IsSupported(kind))
        {
            error = ProcessingError.UnsupportedFeature;
            return false;
        }

        if (!Validate(destination, destinationWidth, destinationHeight, destinationStride, out error))
        {
            return false;
        }

        if ((long)destinationWidth * sourceHeight > MaxPixelCount)
        {
            error = ProcessingError.DimensionTooLarge;
            return false;
        }

        if (kind == ResamplerKind.Nearest)
        {
            ResizeNearest(source, sourceWidth, sourceHeight, sourceStride, destination, destinationWidth, destinationHeight, destinationStride);
            error = ProcessingError.None;
            return true;
        }

        var tableX = GetTable(sourceWidth, destinationWidth, kind);
        var tableY = GetTable(sourceHeight, destinationHeight, kind);
        var intermediateLength = (long)destinationWidth * sourceHeight * 4;
        var scratch = BufferPool.Rent((int)intermediateLength, out var intermediate);
        try
        {
            for (var y = 0; y < sourceHeight; y++)
            {
                var sourceRow = source.Slice(y * sourceStride, sourceWidth * 4);
                var destinationRow = intermediate.Slice(y * destinationWidth * 4, destinationWidth * 4);
                ResampleRow(sourceRow, destinationRow, destinationWidth, tableX);
            }

            var intermediateStride = destinationWidth * 4;
            for (var y = 0; y < destinationHeight; y++)
            {
                var destinationRow = destination.Slice(y * destinationStride, destinationWidth * 4);
                ResampleColumn(intermediate, intermediateStride, destinationWidth, sourceHeight, destinationRow, tableY, y);
            }
        }
        finally
        {
            BufferPool.Return(scratch);
        }

        error = ProcessingError.None;
        return true;
    }

    /// <summary>未知采样器返回 UnsupportedFeature，避免 Kernel 的 default 分支静默按 Lanczos3 输出。</summary>
    private static bool IsSupported(ResamplerKind kind) =>
        kind is ResamplerKind.Nearest or ResamplerKind.Bilinear or ResamplerKind.Bicubic
            or ResamplerKind.Lanczos2 or ResamplerKind.Lanczos3;

    private static bool Validate(ReadOnlySpan<byte> pixels, int width, int height, int stride, out ProcessingError error)
    {
        if (width <= 0 || height <= 0 || stride < width * 4)
        {
            error = ProcessingError.InvalidArgument;
            return false;
        }

        var required = (long)stride * (height - 1) + width * 4L;
        if (pixels.Length < required)
        {
            error = ProcessingError.DestinationTooSmall;
            return false;
        }

        error = ProcessingError.None;
        return true;
    }

    private static void ResizeNearest(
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
                destinationRow[x * 4] = sourceRow[offset];
                destinationRow[x * 4 + 1] = sourceRow[offset + 1];
                destinationRow[x * 4 + 2] = sourceRow[offset + 2];
                destinationRow[x * 4 + 3] = sourceRow[offset + 3];
            }
        }
    }

    private static void ResampleRow(ReadOnlySpan<byte> source, Span<byte> destination, int destinationWidth, WeightTable table)
    {
        for (var x = 0; x < destinationWidth; x++)
        {
            var offset = table.Offsets[x];
            var count = table.Counts[x];
            var start = table.Starts[x];
            long a0 = 0, a1 = 0, a2 = 0, a3 = 0;
            for (var t = 0; t < count; t++)
            {
                var weight = table.Weights[offset + t];
                var p = (start + t) * 4;
                a0 += (long)weight * source[p];
                a1 += (long)weight * source[p + 1];
                a2 += (long)weight * source[p + 2];
                a3 += (long)weight * source[p + 3];
            }

            destination[x * 4] = Clamp(a0);
            destination[x * 4 + 1] = Clamp(a1);
            destination[x * 4 + 2] = Clamp(a2);
            destination[x * 4 + 3] = Clamp(a3);
        }
    }

    private static void ResampleColumn(ReadOnlySpan<byte> intermediate, int intermediateStride, int width, int sourceHeight, Span<byte> destinationRow, WeightTable table, int y)
    {
        var offset = table.Offsets[y];
        var count = table.Counts[y];
        var start = table.Starts[y];
        for (var x = 0; x < width; x++)
        {
            long a0 = 0, a1 = 0, a2 = 0, a3 = 0;
            for (var t = 0; t < count; t++)
            {
                var weight = table.Weights[offset + t];
                var p = (start + t) * intermediateStride + x * 4;
                a0 += (long)weight * intermediate[p];
                a1 += (long)weight * intermediate[p + 1];
                a2 += (long)weight * intermediate[p + 2];
                a3 += (long)weight * intermediate[p + 3];
            }

            destinationRow[x * 4] = Clamp(a0);
            destinationRow[x * 4 + 1] = Clamp(a1);
            destinationRow[x * 4 + 2] = Clamp(a2);
            destinationRow[x * 4 + 3] = Clamp(a3);
        }
    }

    private static byte Clamp(long value)
    {
        var rounded = (value + 32768) >> 16;
        return rounded <= 0 ? (byte)0 : rounded >= 255 ? (byte)255 : (byte)rounded;
    }

    private static WeightTable GetTable(int sourceSize, int destinationSize, ResamplerKind kind)
    {
        var key = (sourceSize, destinationSize, kind);
        lock (TableLock)
        {
            if (TableCache.TryGetValue(key, out var cached))
            {
                return cached;
            }
        }

        var built = WeightTable.Build(sourceSize, destinationSize, kind);
        lock (TableLock)
        {
            if (TableCache.Count < MaxCachedTables)
            {
                TableCache[key] = built;
            }
        }

        return built;
    }

    private sealed class WeightTable
    {
        public readonly int[] Starts;
        public readonly int[] Counts;
        public readonly int[] Offsets;
        public readonly int[] Weights;

        private WeightTable(int[] starts, int[] counts, int[] offsets, int[] weights)
        {
            Starts = starts;
            Counts = counts;
            Offsets = offsets;
            Weights = weights;
        }

        public static WeightTable Build(int sourceSize, int destinationSize, ResamplerKind kind)
        {
            var starts = new int[destinationSize];
            var counts = new int[destinationSize];
            var offsets = new int[destinationSize];
            var weights = new List<int>(destinationSize * 4);

            var scale = (double)sourceSize / destinationSize;
            var filterScale = Math.Max(1.0, scale);
            var radius = Radius(kind);
            var support = radius * filterScale;

            for (var i = 0; i < destinationSize; i++)
            {
                var center = (i + 0.5) * scale;
                var start = (int)Math.Ceiling(center - support - 0.5);
                var end = (int)Math.Floor(center + support - 0.5);
                start = Math.Max(0, start);
                end = Math.Min(sourceSize - 1, end);
                if (end < start)
                {
                    var nearest = Math.Clamp((int)center, 0, sourceSize - 1);
                    start = nearest;
                    end = nearest;
                }

                var count = end - start + 1;
                var raw = new double[count];
                double sum = 0;
                for (var t = 0; t < count; t++)
                {
                    var distance = (start + t + 0.5 - center) / filterScale;
                    var weight = Kernel(kind, distance);
                    raw[t] = weight;
                    sum += weight;
                }

                if (sum <= 0)
                {
                    raw[0] = 1;
                    sum = 1;
                }

                starts[i] = start;
                counts[i] = count;
                offsets[i] = weights.Count;
                var accumulated = 0;
                for (var t = 0; t < count; t++)
                {
                    var quantized = (int)Math.Round(raw[t] / sum * 65536);
                    accumulated += quantized;
                    weights.Add(quantized);
                }

                weights[weights.Count - 1] += 65536 - accumulated;
            }

            return new WeightTable(starts, counts, offsets, weights.ToArray());
        }

        private static double Kernel(ResamplerKind kind, double x)
        {
            var absolute = Math.Abs(x);
            switch (kind)
            {
                case ResamplerKind.Bilinear:
                    return absolute < 1 ? 1 - absolute : 0;
                case ResamplerKind.Bicubic:
                    // Catmull-Rom（a = -0.5）
                    if (absolute < 1) return (1.5 * absolute - 2.5) * absolute * absolute + 1;
                    if (absolute < 2) return ((-0.5 * absolute + 2.5) * absolute - 4) * absolute + 2;
                    return 0;
                case ResamplerKind.Lanczos2:
                    return Lanczos(absolute, 2);
                case ResamplerKind.Lanczos3:
                    return Lanczos(absolute, 3);
                default:
                    return 0;
            }
        }

        private static double Radius(ResamplerKind kind) => kind switch
        {
            ResamplerKind.Bilinear => 1.0,
            ResamplerKind.Bicubic => 2.0,
            ResamplerKind.Lanczos2 => 2.0,
            ResamplerKind.Lanczos3 => 3.0,
            _ => 3.0,
        };

        private static double Lanczos(double absolute, int lobes)
        {
            if (absolute >= lobes) return 0;
            if (absolute == 0) return 1;
            var pix = Math.PI * absolute;
            return lobes * Math.Sin(pix) * Math.Sin(pix / lobes) / (pix * pix);
        }
    }
}
