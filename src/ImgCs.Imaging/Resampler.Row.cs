using System.Runtime.Intrinsics;

namespace ImgCs.Imaging;

// 行重采样内核（水平趟与垂直窗口趟）。从 Resampler.cs 拆出：预乘路径复用同一内核，
// 主文件回到 400 行以内（ADR-022 决策 4）。
internal static partial class Resampler
{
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
}
