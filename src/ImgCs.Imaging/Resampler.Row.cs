using System.Buffers.Binary;
using System.Runtime.Intrinsics;

namespace ImgCs.Imaging;

// 行重采样内核（水平趟与垂直窗口趟）。从 Resampler.cs 拆出：预乘路径复用同一内核，
// 主文件回到 400 行以内（ADR-022 决策 4）。
internal static partial class Resampler
{
    /// <summary>
    /// P3-2（2026-12-14）：4 个像素字节一次装入 Vector128&lt;int&gt;。
    /// 旧写法用 4 个标量实参构造，x86 上展开为多次插 lane；这里改为一次 4 字节读
    /// 加两级零扩展（vmovd + vpmovzxbw + vpmovzxwd），结果逐元素相同。
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static Vector128<int> LoadPixel4(ReadOnlySpan<byte> source, int offset)
    {
        var packed = Vector128.CreateScalar(BinaryPrimitives.ReadUInt32LittleEndian(source[offset..])).AsByte();
        return Vector128.WidenLower(Vector128.WidenLower(packed)).AsInt32();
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
                acc0 += LoadPixel4(source, p) * Vector128.Create(table.Weights[offset + t]);
                acc1 += LoadPixel4(source, p + 4) * Vector128.Create(table.Weights[offset + t + 1]);
            }

            if (t < count)
            {
                acc0 += LoadPixel4(source, p) * Vector128.Create(table.Weights[offset + t]);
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
                acc0 += LoadPixel4(strip, p0) * Vector128.Create(table.Weights[offset + t]);
                acc1 += LoadPixel4(strip, p1) * Vector128.Create(table.Weights[offset + t + 1]);
            }

            if (t < count)
            {
                var p = ((start + t) & windowMask) * stripStride + col;
                acc0 += LoadPixel4(strip, p) * Vector128.Create(table.Weights[offset + t]);
            }

            var total = acc0 + acc1;
            destinationRow[x * 4] = Clamp(total.GetElement(0));
            destinationRow[x * 4 + 1] = Clamp(total.GetElement(1));
            destinationRow[x * 4 + 2] = Clamp(total.GetElement(2));
            destinationRow[x * 4 + 3] = Clamp(total.GetElement(3));
        }
    }
}
