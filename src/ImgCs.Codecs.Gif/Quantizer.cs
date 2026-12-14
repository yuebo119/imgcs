// GIF 中位切分量化（ADR-GIF-QUANT）：唯一色统计 + 盒子切分 + 5-5-5 映射缓存。
using System.Runtime.InteropServices;
using ImgCs.Primitives.Memory;

namespace ImgCs.Codecs.Gif;

/// <summary>中位切分量化（ADR-GIF-QUANT）：唯一色统计 + 盒子切分 + 5-5-5 映射缓存。</summary>
internal static partial class Quantizer
{
    /// <summary>诊断：把计时戳差转成 ms（仅 PhaseTrace 为 true 时调用）。</summary>
    private static double PhaseMs(long start) =>
        (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
    public static (byte R, byte G, byte B)[] Build(ReadOnlySpan<byte> rgba, int width, int height, int stride, int maxColors, bool transparency, Span<byte> indices, out int usedColors, bool dither = false)
    {
        // 精确颜色统计（≤ ExactColorLimit 时保持「唯一色往返无损」）；超过阈值切 5-5-5 直方图，
        // 把 MedianCut 的输入规模从「唯一色数」压到 ≤ 32768（WhiteNoise 的 207 万色降到 3 万级）。
        // 阈值取 5-5-5 桶数上限（32768）：唯一色少于该值时，精确路径的输入规模本来就小于
        // 直方图路径，切换只会变慢（实测 Gradient 唯一色约数千，切 4096 后反而慢 40%）。
        const int ExactColorLimit = 32768;
        var hasTransparent = false;
        var allocStart = GifCodec.AllocNow();
        // 计时门控：PhaseTrace 关闭时零分配、零取时（诊断只在该开关下才有意义）。
        var trace = GifCodec.PhaseTrace;
        var phaseStart = trace ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;

        // 少色快速路径：先扫前 4096 个不透明像素探测唯一色。若 ≤ FastPathColors，
        // 全量改用线性小表（无哈希），省掉每像素一次 Dictionary 操作。
        // 依据：TextLike 类语料只有 2 色，量化 20 ms 里统计 8.6 + 映射 10.8 全是哈希开销。
        const int FastPathColors = 16;
        var probeUnique = new int[FastPathColors];
        var probeCount = 0;
        var probeOverflow = false;
        var probeLimit = Math.Min(width * height, 4096);
        for (var p = 0; p < probeLimit && !probeOverflow; p++)
        {
            var offset = p * 4;
            if (transparency && rgba[offset + 3] < 128) continue;
            var key = rgba[offset] << 16 | rgba[offset + 1] << 8 | rgba[offset + 2];
            var found = false;
            for (var q = 0; q < probeCount; q++)
            {
                if (probeUnique[q] == key) { found = true; break; }
            }

            if (found) continue;
            if (probeCount >= FastPathColors) { probeOverflow = true; break; }
            probeUnique[probeCount++] = key;
        }

        // TP20/G24：快速路径不得越过调用方上限，也不得替代显式抖动映射。
        if (!probeOverflow && !dither && probeCount <= maxColors)
        {
            // 全量确认并统计：线性小表，最多 16 项
            Span<int> keys = stackalloc int[FastPathColors];
            Span<int> countsFast = stackalloc int[FastPathColors];
            var unique = 0;
            var overflow = false;
            for (var y = 0; y < height && !overflow; y++)
            {
                var row = rgba.Slice(y * stride, width * 4);
                ref var rowRef = ref MemoryMarshal.GetReference(row);
                for (var x = 0; x < width; x++)
                {
                    var offset = x * 4;
                    if (transparency && row[offset + 3] < 128)
                    {
                        hasTransparent = true;
                        continue;
                    }

                    // key 取内存序（R 在低字节），一次 32 位读取代三次带边界检查的字节读；
                    // 该 key 只在快速路径内部用于相等比较，调色板顺序由插入序决定，产物不受影响
                    var key = (int)(System.Runtime.CompilerServices.Unsafe.ReadUnaligned<uint>(
                        ref System.Runtime.CompilerServices.Unsafe.Add(ref rowRef, offset)) & 0xFFFFFFu);
                    var slot = -1;
                    for (var q = 0; q < unique; q++)
                    {
                        if (keys[q] == key) { slot = q; break; }
                    }

                    if (slot < 0)
                    {
                        if (unique >= FastPathColors || unique >= maxColors) { overflow = true; break; }
                        slot = unique++;
                        keys[slot] = key;
                    }

                    countsFast[slot]++;
                }
            }

            if (!overflow)
            {
                var fastPalette = new (byte R, byte G, byte B)[unique];
                for (var i = 0; i < unique; i++)
                {
                    fastPalette[i] = ((byte)keys[i], (byte)(keys[i] >> 8), (byte)(keys[i] >> 16));
                }

                for (var y = 0; y < height; y++)
                {
                    var row = rgba.Slice(y * stride, width * 4);
                    ref var rowRef = ref MemoryMarshal.GetReference(row);
                    var indexRow = y * width;
                    for (var x = 0; x < width; x++)
                    {
                        var offset = x * 4;
                        if (transparency && row[offset + 3] < 128)
                        {
                            indices[indexRow + x] = (byte)unique;
                            continue;
                        }

                        var key = (int)(System.Runtime.CompilerServices.Unsafe.ReadUnaligned<uint>(
                            ref System.Runtime.CompilerServices.Unsafe.Add(ref rowRef, offset)) & 0xFFFFFFu);
                        var slot = 0;
                        for (var q = 0; q < unique; q++)
                        {
                            if (keys[q] == key) { slot = q; break; }
                        }

                        indices[indexRow + x] = (byte)slot;
                    }
                }

                if (trace)
                {
                    GifCodec.QuantizeDiag = (false, unique);
                    GifCodec.QuantizeBreakdown = (0, 0, PhaseMs(phaseStart));
                }

                usedColors = unique;
                GifCodec.AllocMark("q-fast", ref allocStart);
                return fastPalette;
            }
        }

        // 精确统计改开放寻址表（2×上限槽位，负载 ≤0.5），替代 Dictionary 的逐项扩容；
        // scanOrder 记录插入顺序，复现 Dictionary 枚举顺序，MedianCut 输入顺序与产物字节不变。
        const int ScanSlots = 1 << 16;
        (byte R, byte G, byte B)[] palette;
        var useHistogram = false;
        var histogramMs = 0.0;
        var scanKeys = System.Buffers.ArrayPool<int>.Shared.Rent(ScanSlots);
        var scanCounts = System.Buffers.ArrayPool<int>.Shared.Rent(ScanSlots);
        var scanOrder = System.Buffers.ArrayPool<int>.Shared.Rent(ExactColorLimit + 1);
        var histogram = System.Buffers.ArrayPool<int>.Shared.Rent(32768);
        try
        {
            Array.Fill(scanKeys, -1, 0, ScanSlots);
            Array.Clear(histogram, 0, 32768);
            var scanUnique = 0;

            for (var y = 0; y < height; y++)
            {
                var row = rgba.Slice(y * stride, width * 4);
                for (var x = 0; x < width; x++)
                {
                    var offset = x * 4;
                    if (transparency && row[offset + 3] < 128)
                    {
                        hasTransparent = true;
                        continue;
                    }

                    var r = row[offset];
                    var g = row[offset + 1];
                    var b = row[offset + 2];
                    if (!useHistogram)
                    {
                        var key = r << 16 | g << 8 | b;
                        var slot = (int)((uint)key * 0x9E3779B1u >> 16) & (ScanSlots - 1);
                        while (true)
                        {
                            var existing = scanKeys[slot];
                            if (existing == key)
                            {
                                scanCounts[slot]++;
                                break;
                            }

                            if (existing < 0)
                            {
                                scanKeys[slot] = key;
                                scanCounts[slot] = 1;
                                scanOrder[scanUnique++] = slot;
                                break;
                            }

                            slot = (slot + 1) & (ScanSlots - 1);
                        }

                        if (scanUnique > ExactColorLimit)
                        {
                            // 越界：按插入顺序把精确计数并入 5-5-5 直方图，后续走桶统计
                            for (var i = 0; i < scanUnique; i++)
                            {
                                var s = scanOrder[i];
                                var k = scanKeys[s];
                                var bin = (((k >> 16) & 0xFF) >> 3) << 10 | (((k >> 8) & 0xFF) >> 3) << 5 | ((k & 0xFF) >> 3);
                                histogram[bin] += scanCounts[s];
                            }

                            useHistogram = true;
                        }
                    }
                    else
                    {
                        histogram[(r >> 3) << 10 | (g >> 3) << 5 | (b >> 3)]++;
                    }
                }
            }

            histogramMs = trace ? PhaseMs(phaseStart) : 0;
            GifCodec.AllocMark("q-scan", ref allocStart);
            if (trace) phaseStart = System.Diagnostics.Stopwatch.GetTimestamp();
            if (trace)
            {
                GifCodec.QuantizeDiag = (useHistogram, useHistogram ? 0 : scanUnique);
            }

            if (useHistogram)
            {
                var filled = 0;
                for (var bin = 0; bin < 32768; bin++)
                {
                    if (histogram[bin] != 0) filled++;
                }

                // 颜色表用两条 int 数组承接（8 B/元素，池租借）；scanOrder 复用为索引序列（容量 ≥ 32769）
                var colorKeys = System.Buffers.ArrayPool<int>.Shared.Rent(Math.Max(1, filled));
                var colorCounts = System.Buffers.ArrayPool<int>.Shared.Rent(Math.Max(1, filled));
                try
                {
                    var next = 0;
                    for (var bin = 0; bin < 32768; bin++)
                    {
                        var count = histogram[bin];
                        if (count == 0) continue;
                        // 5-5-5 桶中心代表色（±4 偏差），与映射阶段使用的同一量化网格一致
                        var r = (byte)((((bin >> 10) & 31) << 3) | 4);
                        var g = (byte)((((bin >> 5) & 31) << 3) | 4);
                        var b = (byte)(((bin & 31) << 3) | 4);
                        colorKeys[next] = r << 16 | g << 8 | b;
                        colorCounts[next] = count;
                        scanOrder[next] = next;
                        next++;
                    }

                    palette = MedianCut(colorKeys, colorCounts, scanOrder, filled, maxColors);
                }
                finally
                {
                    System.Buffers.ArrayPool<int>.Shared.Return(colorKeys);
                    System.Buffers.ArrayPool<int>.Shared.Return(colorCounts);
                }
            }
            else
            {
                // 精确路径：scanOrder 已是插入序的槽位索引，直接作为排序序列（零复制）
                palette = MedianCut(scanKeys, scanCounts, scanOrder, scanUnique, maxColors);
            }
        }
        finally
        {
            System.Buffers.ArrayPool<int>.Shared.Return(scanKeys);
            System.Buffers.ArrayPool<int>.Shared.Return(scanCounts);
            System.Buffers.ArrayPool<int>.Shared.Return(scanOrder);
            System.Buffers.ArrayPool<int>.Shared.Return(histogram);
        }

        GifCodec.AllocMark("q-colors", ref allocStart);
        var medianCutMs = trace ? PhaseMs(phaseStart) : 0;
        if (trace) phaseStart = System.Diagnostics.Stopwatch.GetTimestamp();

        if (dither)
        {
            // 抖动路径逐像素扩散误差，不能走精确字典与 5-5-5 缓存（会抹掉扩散效果）。
            MapWithDither(rgba, width, height, stride, palette, transparency, indices);
            if (trace)
            {
                GifCodec.QuantizeBreakdown = (histogramMs, medianCutMs, PhaseMs(phaseStart));
            }

            usedColors = palette.Length;
            GifCodec.AllocMark("q-map", ref allocStart);
            return palette;
        }

        // 精确颜色直映射（唯一色 ≤ 调色板容量时往返无损），其余走 5-5-5 缓存。
        // 走 5-5-5 直方图路径时唯一色必然远超调色板容量，跳过精确字典以省一次逐像素查找。
        // P2-4（2026-12-15）：旧实现虽建空字典，循环内仍每像素调 TryGetValue 必然落空；
        // 用 hasExact 常量分支短路字典调用，行为逐像素等价。
        var exact = useHistogram ? [] : new Dictionary<int, byte>(palette.Length);
        var hasExact = !useHistogram;
        if (hasExact)
        {
            for (var i = 0; i < palette.Length; i++)
            {
                var key = palette[i].R << 16 | palette[i].G << 8 | palette[i].B;
                exact.TryAdd(key, (byte)i);
            }
        }

        var cache = System.Buffers.ArrayPool<int>.Shared.Rent(32768);
        Array.Fill(cache, -1, 0, 32768);
        _ = hasTransparent;

        for (var y = 0; y < height; y++)
        {
            var row = rgba.Slice(y * stride, width * 4);
            for (var x = 0; x < width; x++)
            {
                var offset = x * 4;
                if (transparency && row[offset + 3] < 128)
                {
                    indices[y * width + x] = (byte)palette.Length; // 透明索引紧随调色板
                    continue;
                }

                if (hasExact && exact.TryGetValue(row[offset] << 16 | row[offset + 1] << 8 | row[offset + 2], out var exactIndex))
                {
                    indices[y * width + x] = exactIndex;
                    continue;
                }

                var key = (row[offset] >> 3) << 10 | (row[offset + 1] >> 3) << 5 | (row[offset + 2] >> 3);
                var cached = cache[key];
                if (cached < 0)
                {
                    cached = Nearest(palette, row[offset], row[offset + 1], row[offset + 2]);
                    cache[key] = cached;
                }

                indices[y * width + x] = (byte)cached;
            }
        }

        if (trace)
        {
            GifCodec.QuantizeBreakdown = (histogramMs, medianCutMs, PhaseMs(phaseStart));
        }

        usedColors = palette.Length;
        GifCodec.AllocMark("q-map", ref allocStart);
        System.Buffers.ArrayPool<int>.Shared.Return(cache);
        return palette;
    }

}
