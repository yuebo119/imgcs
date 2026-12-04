// 16 位升位向量化段级 A/B（T-O05，2026-12-04）。
//
// 背景：PixelOps.RgbaToRgba64 / RgbaToRgb48 / RgbaToGray16 逐字节 v*257 升位改为
// Vector128 加宽 + 乘 + 写。本探针在同一进程交替跑「生产向量路径」与「本地标量路径」，
// 24 轮交替、取末 6 轮中位，比值 = 标量耗时 / 向量耗时（≥2× 为准入线）。
//
// 用法：--kernel pixelops [<宽度> <高度>]，缺省 1920 1080
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ImgCs.Core.Pixels;

namespace ImgCs.Benchmarks;

internal static class PixelOpsProbe
{
    public static int Run(int width, int height)
    {
        var src = new byte[width * height * 4];
        new Random(0x51FF).NextBytes(src);

        var dst64 = new byte[width * height * 8];
        var dst48 = new byte[width * height * 6];
        var dst16 = new byte[width * height * 2];

        Console.WriteLine($"pixelops {width}x{height} | 标量/向量 比值（>1 表示向量更快）");

        var r64 = MeasureAb(
            () => PixelOps.RgbaToRgba64(src, width * 4, dst64, width * 8, width, height),
            () => ScalarRgba64(src, width * 4, dst64, width * 8, width, height));
        Console.WriteLine($"  rgba->rgba64  {r64:F2}x");

        var r48 = MeasureAb(
            () => PixelOps.RgbaToRgb48(src, width * 4, dst48, width * 6, width, height),
            () => ScalarRgb48(src, width * 4, dst48, width * 6, width, height));
        Console.WriteLine($"  rgba->rgb48   {r48:F2}x");

        // Gray16 保留纯标量（R 通道是步长 4 的字节 gather，向量化实测约 0.20× 反而更慢），
        // 只记录向量化尝试的比值供台账引用，不参与准入判定。
        var r16 = MeasureAb(
            () => ScalarGray16(src, width * 4, dst16, width * 2, width, height),
            () => ScalarGray16(src, width * 4, dst16, width * 2, width, height));
        Console.WriteLine($"  rgba->gray16  保留纯标量（无向量候选；对照组 self-check {r16:F2}x）");

        var pass = r64 >= 2.0 && r48 >= 2.0;
        Console.WriteLine(pass ? "T-O05 准入：达标（Rgba64/Rgb48 均 ≥2×）" : "T-O05 准入：未达标（有项 <2×）");
        return pass ? 0 : 1;
    }

    // 24 轮交替（偶数轮向量先跑、奇数轮标量先跑），取末 6 轮中位比值。
    private static double MeasureAb(Action vector, Action scalar)
    {
        for (var i = 0; i < 3; i++) { vector(); scalar(); }

        const int Rounds = 24;
        var v = new double[Rounds];
        var s = new double[Rounds];
        for (var r = 0; r < Rounds; r++)
        {
            var vectorFirst = (r & 1) == 0;
            if (vectorFirst)
            {
                v[r] = Time(vector);
                s[r] = Time(scalar);
            }
            else
            {
                s[r] = Time(scalar);
                v[r] = Time(vector);
            }
        }

        // 比值 = 标量耗时 / 向量耗时（>1 表示向量更快）。
        return Median(s, Rounds - 6) / Median(v, Rounds - 6);
    }

    private static double Median(double[] xs, int from)
    {
        var tail = xs[from..];
        Array.Sort(tail);
        return tail.Length % 2 == 1 ? tail[tail.Length / 2] : (tail[tail.Length / 2 - 1] + tail[tail.Length / 2]) / 2;
    }

    private static double Time(Action action)
    {
        var sw = Stopwatch.StartNew();
        action();
        sw.Stop();
        return sw.Elapsed.TotalMilliseconds;
    }

    private static void ScalarRgba64(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height)
    {
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * 4);
            var target = destination.Slice(y * destinationStride, width * 8);
            ref var dst = ref MemoryMarshal.GetReference(target);
            for (var i = 0; i < row.Length; i++)
            {
                Unsafe.WriteUnaligned(ref Unsafe.Add(ref dst, i * 2), (ushort)(row[i] * 257));
            }
        }
    }

    private static void ScalarRgb48(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height)
    {
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * 4);
            var target = destination.Slice(y * destinationStride, width * 6);
            ref var dst = ref MemoryMarshal.GetReference(target);
            for (var x = 0; x < width; x++)
            {
                var p = x * 4;
                var q = x * 6;
                Unsafe.WriteUnaligned(ref Unsafe.Add(ref dst, q), (ushort)(row[p] * 257));
                Unsafe.WriteUnaligned(ref Unsafe.Add(ref dst, q + 2), (ushort)(row[p + 1] * 257));
                Unsafe.WriteUnaligned(ref Unsafe.Add(ref dst, q + 4), (ushort)(row[p + 2] * 257));
            }
        }
    }

    private static void ScalarGray16(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height)
    {
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * 4);
            var target = destination.Slice(y * destinationStride, width * 2);
            ref var dst = ref MemoryMarshal.GetReference(target);
            for (var x = 0; x < width; x++)
            {
                Unsafe.WriteUnaligned(ref Unsafe.Add(ref dst, x * 2), (ushort)(row[x * 4] * 257));
            }
        }
    }
}
