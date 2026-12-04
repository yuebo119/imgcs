using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using ImgCs.Primitives.Memory;

namespace ImgCs.Imaging;

/// <summary>
/// 分离式两趟重采样：先水平到中间行集合，再垂直到目标。权重 Q16 定点，
/// 像素累加全整数；权重表按 (源尺寸,目标尺寸,采样器) 缓存，热路径不重复计算。
/// </summary>
internal static class Resampler
{
    private const int MaxCachedTables = 64;

    // LRU：命中移到队首，超限淘汰队尾。旧实现「满 64 后新尺寸不再缓存」会让多尺寸工作集
    // （如批量缩略图）在饱和后每次都重建权重表。
    private static readonly Dictionary<(int Source, int Destination, ResamplerKind Kind), LinkedListNode<((int Source, int Destination, ResamplerKind Kind) Key, WeightTable Table)>> TableCache = new();
    private static readonly LinkedList<((int Source, int Destination, ResamplerKind Kind) Key, WeightTable Table)> TableOrder = new();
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

        if ((long)destinationWidth * sourceHeight > ImageSizeLimits.MaxPixels)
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
        // T-O08：垂直趟改为滑动窗口 strip。原实现整幅中间缓冲 destinationWidth×sourceHeight×4
        // （4000×3000→8000×6000 约 96 MB）；strip 只保留「垂直核最大跨度」向上取 2 的幂的行，
        // 输出行按需生成源行（Starts 随 y 单调，窗口以 2 的幂掩码环绕），峰值降到 O(窗口×destWidth)。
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
        var generated = 0;
        for (var y = 0; y < destinationHeight; y++)
        {
            var required = tableY.Starts[y] + tableY.Counts[y];
            while (generated < required)
            {
                var sourceRow = source.Slice(generated * sourceStride, sourceWidth * 4);
                var targetRow = strip.Slice((generated & windowMask) * stripStride, stripStride);
                ResampleRow(sourceRow, targetRow, destinationWidth, tableX);
                generated++;
            }

            var destinationRow = destination.Slice(y * destinationStride, destinationWidth * 4);
            ResampleColumnWindow(strip, stripStride, windowMask, destinationWidth, destinationRow, tableY, y);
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

            // 4 通道装进一个 Vector128<int>，逐 tap 乘权重累加；两个累加器打断依赖链。
            // Q16 权重 × 8 位像素 ≤ 16,711,680；count ≤ 16 时累加上限 ≈ 2.67e8，在 int32 内
            // （原标量实现用 long 是保守；等价性由 ResamplerSimdEquivalenceTests 锁定）。
            var acc0 = Vector128<int>.Zero;
            var acc1 = Vector128<int>.Zero;
            var p = start * 4;
            var t = 0;
            for (; t + 1 < count; t += 2, p += 8)
            {
                acc0 += Vector128.Create((int)source[p], (int)source[p + 1], (int)source[p + 2], (int)source[p + 3])
                        * Vector128.Create(table.Weights[offset + t]);
                acc1 += Vector128.Create((int)source[p + 4], (int)source[p + 5], (int)source[p + 6], (int)source[p + 7])
                        * Vector128.Create(table.Weights[offset + t + 1]);
            }

            if (t < count)
            {
                acc0 += Vector128.Create((int)source[p], (int)source[p + 1], (int)source[p + 2], (int)source[p + 3])
                        * Vector128.Create(table.Weights[offset + t]);
            }

            var total = acc0 + acc1;
            destination[x * 4] = Clamp(total.GetElement(0));
            destination[x * 4 + 1] = Clamp(total.GetElement(1));
            destination[x * 4 + 2] = Clamp(total.GetElement(2));
            destination[x * 4 + 3] = Clamp(total.GetElement(3));
        }
    }

    private static void ResampleColumnWindow(ReadOnlySpan<byte> strip, int stripStride, int windowMask, int width, Span<byte> destinationRow, WeightTable table, int y)
    {
        var offset = table.Offsets[y];
        var count = table.Counts[y];
        var start = table.Starts[y];

        // 与整幅版同一累加形态（两个 acc 打断依赖链）；行访问经 2 的幂掩码环绕到 strip 槽。
        for (var x = 0; x < width; x++)
        {
            var acc0 = Vector128<int>.Zero;
            var acc1 = Vector128<int>.Zero;
            var col = x * 4;
            var t = 0;
            for (; t + 1 < count; t += 2)
            {
                var p0 = ((start + t) & windowMask) * stripStride + col;
                var p1 = ((start + t + 1) & windowMask) * stripStride + col;
                acc0 += Vector128.Create((int)strip[p0], (int)strip[p0 + 1], (int)strip[p0 + 2], (int)strip[p0 + 3])
                        * Vector128.Create(table.Weights[offset + t]);
                acc1 += Vector128.Create((int)strip[p1], (int)strip[p1 + 1], (int)strip[p1 + 2], (int)strip[p1 + 3])
                        * Vector128.Create(table.Weights[offset + t + 1]);
            }

            if (t < count)
            {
                var p = ((start + t) & windowMask) * stripStride + col;
                acc0 += Vector128.Create((int)strip[p], (int)strip[p + 1], (int)strip[p + 2], (int)strip[p + 3])
                        * Vector128.Create(table.Weights[offset + t]);
            }

            var total = acc0 + acc1;
            destinationRow[x * 4] = Clamp(total.GetElement(0));
            destinationRow[x * 4 + 1] = Clamp(total.GetElement(1));
            destinationRow[x * 4 + 2] = Clamp(total.GetElement(2));
            destinationRow[x * 4 + 3] = Clamp(total.GetElement(3));
        }
    }

    private static byte Clamp(long value)
    {
        var rounded = (value + 32768) >> 16;
        return rounded <= 0 ? (byte)0 : rounded >= 255 ? (byte)255 : (byte)rounded;
    }

    /// <summary>int32 累加器的 clamp：与 <see cref="Clamp(long)"/> 同一定点语义。</summary>
    private static byte Clamp(int value)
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
                TableOrder.Remove(cached);
                TableOrder.AddFirst(cached);
                return cached.Value.Table;
            }
        }

        var built = WeightTable.Build(sourceSize, destinationSize, kind);
        lock (TableLock)
        {
            // 双检：并发构建同一 key 时保留先入表的实例，避免同尺寸在两线程间使用不同表。
            if (TableCache.TryGetValue(key, out var existing))
            {
                TableOrder.Remove(existing);
                TableOrder.AddFirst(existing);
                return existing.Value.Table;
            }

            var node = TableOrder.AddFirst((key, built));
            TableCache[key] = node;
            if (TableCache.Count > MaxCachedTables)
            {
                var last = TableOrder.Last!;
                TableOrder.RemoveLast();
                TableCache.Remove(last.Value.Key);
            }

            return built;
        }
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
            return lobes * SinPi(absolute) * SinPi(absolute / lobes) / (pix * pix);
        }
    }

    /// <summary>
    /// sin(πx) 的确定性实现（NFR-06）：只用 +、-、*、/ 与编译期常量，不依赖平台 libm。
    /// <see cref="Math.Sin"/> 在不同 CRT/libm 上可有末位差异，经 Q16 量化后可能改变权重。
    /// 参数须非负且落在权重推导的 [0, 3) 区间；[0, π/2] 用 13 阶 Taylor 截断，误差优于 1e-9。
    /// </summary>
    internal static double SinPi(double x)
    {
        if (x >= 2.0) x -= 2.0;
        return x >= 1.0 ? -SinPiHalf(x - 1.0) : SinPiHalf(x);
    }

    private static double SinPiHalf(double t)
    {
        if (t > 0.5) t = 1.0 - t;
        var z = Math.PI * t;
        var z2 = z * z;
        return z * (1.0 + z2 * (-1.0 / 6.0 + z2 * (1.0 / 120.0 + z2 * (-1.0 / 5040.0 + z2 * (1.0 / 362880.0 + z2 * (-1.0 / 39916800.0 + z2 * (1.0 / 6227020800.0)))))));
    }
}
