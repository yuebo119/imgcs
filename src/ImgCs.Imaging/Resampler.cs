using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using ImgCs.Primitives.Memory;

namespace ImgCs.Imaging;

/// <summary>
/// 分离式两趟重采样：先水平到中间行集合，再垂直到目标。权重 Q16 定点，
/// 像素累加全整数；权重表按 (源尺寸,目标尺寸,采样器) 缓存，热路径不重复计算。
/// </summary>
internal static partial class Resampler
{
    private const int MaxCachedTables = 64;

    /// <summary>权重表缓存总字节预算（审计修复 2026-12-14）：64 项无字节上限时最坏约百 MB 常驻。</summary>
    private const long MaxCachedBytes = 8L << 20;

    private static long _cachedBytes;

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
        out ProcessingError error,
        bool premultiplyAlpha = false,
        int bytesPerPixel = 4)
    {
        if (!Validate(source, sourceWidth, sourceHeight, sourceStride, bytesPerPixel, out error))
        {
            return false;
        }

        if (!IsSupported(kind))
        {
            error = ProcessingError.UnsupportedFeature;
            return false;
        }

        if (!Validate(destination, destinationWidth, destinationHeight, destinationStride, bytesPerPixel, out error))
        {
            return false;
        }

        // TP09/P2-G11：按目标尺寸判定（与 EnsureDestination 同口径），废止
        // destWidth×sourceHeight 代理判据（误杀横向放大合法目标且不校验 dest MaxEdge）。
        if (destinationWidth > ImageSizeLimits.MaxEdge || destinationHeight > ImageSizeLimits.MaxEdge ||
            (long)destinationWidth * destinationHeight > ImageSizeLimits.MaxPixels)
        {
            error = ProcessingError.DimensionTooLarge;
            return false;
        }

        // 预乘只对 4 字节 RGBA 布局有意义（IR-04）；其它布局忽略该开关。
        if (premultiplyAlpha && bytesPerPixel == 4) return TryResizePremultiplied(source, sourceWidth, sourceHeight, sourceStride, destination, destinationWidth, destinationHeight, destinationStride, kind, out error);

        if (kind == ResamplerKind.Nearest)
        {
            ResizeNearest(source, sourceWidth, sourceHeight, sourceStride, destination, destinationWidth, destinationHeight, destinationStride, bytesPerPixel);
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
        var stripStride = destinationWidth * bytesPerPixel;
        // TP09/O1：strip 硬顶 64 MB。极端宽高比下窗口行数×目标行宽可达数百 MB，
        // 超顶显式拒绝而非无界租借（触发条件见方案 §5.6 O1，硬顶为防御性上限）。
        if ((long)windowSize * stripStride > 64L * 1024 * 1024)
        {
            error = ProcessingError.DimensionTooLarge;
            return false;
        }

        using var stripOwner = new PooledBuffer(windowSize * stripStride);
        var strip = stripOwner.View;
        var generated = 0;
        for (var y = 0; y < destinationHeight; y++)
        {
            var required = tableY.Starts[y] + tableY.Counts[y];
            while (generated < required)
            {
                var sourceRow = source.Slice(generated * sourceStride, sourceWidth * bytesPerPixel);
                var targetRow = strip.Slice((generated & windowMask) * stripStride, stripStride);
                if (bytesPerPixel == 4) ResampleRow(sourceRow, targetRow, destinationWidth, tableX);
                else ResampleRowScalar(sourceRow, targetRow, destinationWidth, tableX, bytesPerPixel);
                generated++;
            }

            var destinationRow = destination.Slice(y * destinationStride, destinationWidth * bytesPerPixel);
            if (bytesPerPixel == 4) ResampleColumnWindow(strip, stripStride, windowMask, destinationWidth, destinationRow, tableY, y);
            else ResampleColumnWindowScalar(strip, stripStride, windowMask, destinationWidth, destinationRow, tableY, y, bytesPerPixel);
        }

        error = ProcessingError.None;
        return true;
    }

    /// <summary>未知采样器返回 UnsupportedFeature，避免 Kernel 的 default 分支静默按 Lanczos3 输出。</summary>
    private static bool IsSupported(ResamplerKind kind) =>
        kind is ResamplerKind.Nearest or ResamplerKind.Bilinear or ResamplerKind.Bicubic
            or ResamplerKind.Lanczos2 or ResamplerKind.Lanczos3;

    private static bool Validate(ReadOnlySpan<byte> pixels, int width, int height, int stride, int bytesPerPixel, out ProcessingError error)
    {
        if (width <= 0 || height <= 0 || bytesPerPixel <= 0 || stride < width * bytesPerPixel)
        {
            error = ProcessingError.InvalidArgument;
            return false;
        }

        var required = (long)stride * (height - 1) + (long)width * bytesPerPixel;
        if (pixels.Length < required)
        {
            // TP09/P2-G11：源短是调用方数据不完整，与 EnsureSource 同错误码。
            error = ProcessingError.InvalidArgument;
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
        int destinationStride,
        int bytesPerPixel)
    {
        var scaleX = (double)sourceWidth / destinationWidth;
        var scaleY = (double)sourceHeight / destinationHeight;
        for (var y = 0; y < destinationHeight; y++)
        {
            var sourceY = Math.Min(sourceHeight - 1, (int)((y + 0.5) * scaleY));
            var sourceRow = source.Slice(sourceY * sourceStride, sourceWidth * bytesPerPixel);
            var destinationRow = destination.Slice(y * destinationStride, destinationWidth * bytesPerPixel);
            for (var x = 0; x < destinationWidth; x++)
            {
                var sourceX = Math.Min(sourceWidth - 1, (int)((x + 0.5) * scaleX));
                var offset = sourceX * bytesPerPixel;
                for (var c = 0; c < bytesPerPixel; c++)
                {
                    destinationRow[x * bytesPerPixel + c] = sourceRow[offset + c];
                }
            }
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
            _cachedBytes += built.ByteSize;
            // 数量与字节双预算：超限从队尾淘汰，至少保留刚加入的一张。
            while ((TableCache.Count > MaxCachedTables || _cachedBytes > MaxCachedBytes) && TableOrder.Last != node)
            {
                var last = TableOrder.Last!;
                TableOrder.RemoveLast();
                TableCache.Remove(last.Value.Key);
                _cachedBytes -= last.Value.Table.ByteSize;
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

        /// <summary>权重表占用的近似字节数（缓存预算用）。</summary>
        public long ByteSize => (long)(Starts.Length + Counts.Length + Offsets.Length + Weights.Length) * sizeof(int);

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
