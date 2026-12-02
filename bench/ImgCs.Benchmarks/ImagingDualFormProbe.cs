// Imaging 双形态模板化可行性沙盒（2026-12-02）。
// 三版同一滤镜对照：A 手写编译期常量快路径、B 泛型特化（static abstract 布局）、C 通用运行时布局。
// 目的：判断泛型特化能否替代手写双形态而不损失 RGBA8 性能。
// 用法：--kernel imaging-dualform
using System.Diagnostics;
using ImgCs.Imaging;
using ImgCs.Primitives.Pixels;

namespace ImgCs.Benchmarks;

/// <summary>编译期布局契约：实现方的属性在泛型特化后被 JIT 视为常量。</summary>
internal interface IPixelLayout
{
    static abstract int BytesPerPixel { get; }
    static abstract int RedOffset { get; }
    static abstract int GreenOffset { get; }
    static abstract int BlueOffset { get; }
    static abstract int AlphaOffset { get; }
}

internal readonly struct Rgba32Layout : IPixelLayout
{
    public static int BytesPerPixel => 4;
    public static int RedOffset => 0;
    public static int GreenOffset => 1;
    public static int BlueOffset => 2;
    public static int AlphaOffset => 3;
}

/// <summary>泛型滤镜：逻辑与 Filters 的通用布局路径同形，布局常量由类型参数提供。</summary>
internal static class GenericFilters<TLayout> where TLayout : IPixelLayout
{
    public static void Grayscale(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height)
    {
        var bpp = TLayout.BytesPerPixel;
        var r0 = TLayout.RedOffset;
        var g0 = TLayout.GreenOffset;
        var b0 = TLayout.BlueOffset;
        var a0 = TLayout.AlphaOffset;
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * bpp);
            var target = destination.Slice(y * destinationStride, width * bpp);
            for (var x = 0; x < width; x++)
            {
                var p = x * bpp;
                var luma = (byte)((299 * row[p + r0] + 587 * row[p + g0] + 114 * row[p + b0] + 500) / 1000);
                target[p + r0] = luma;
                target[p + g0] = luma;
                target[p + b0] = luma;
                if (a0 >= 0) target[p + a0] = row[p + a0];
            }
        }
    }

    public static void Brightness(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height, int percent)
    {
        var bpp = TLayout.BytesPerPixel;
        var r0 = TLayout.RedOffset;
        var g0 = TLayout.GreenOffset;
        var b0 = TLayout.BlueOffset;
        var a0 = TLayout.AlphaOffset;
        var offset = percent * 255 / 100;
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * bpp);
            var target = destination.Slice(y * destinationStride, width * bpp);
            for (var x = 0; x < width; x++)
            {
                var p = x * bpp;
                target[p + r0] = Clamp(row[p + r0] + offset);
                target[p + g0] = Clamp(row[p + g0] + offset);
                target[p + b0] = Clamp(row[p + b0] + offset);
                if (a0 >= 0) target[p + a0] = row[p + a0];
            }
        }
    }

    private static byte Clamp(int value) => value <= 0 ? (byte)0 : value >= 255 ? (byte)255 : (byte)value;
}

internal static class ImagingDualFormProbe
{
    private const int Width = 1920;
    private const int Height = 1080;
    private const int Rounds = 24;
    private const int Tail = 6;

    public static int Run()
    {
        var source = new byte[Width * Height * 4];
        var rng = new Random(4242);
        rng.NextBytes(source);
        var stride = Width * 4;
        var layout = PixelFormatInfo.Describe(PixelFormat.Rgba32);
        var dstA = new byte[source.Length];
        var dstB = new byte[source.Length];
        var dstC = new byte[source.Length];

        // 产物对拍：三版必须逐字节一致，否则后续计时无意义。
        var mismatches = Check(
            () => Filters.GrayscaleRgba32(source, stride, dstA, stride, Width, Height),
            () => GenericFilters<Rgba32Layout>.Grayscale(source, stride, dstB, stride, Width, Height),
            () => Filters.Grayscale(source, stride, dstC, stride, Width, Height, layout),
            dstA, dstB, dstC);

        Console.WriteLine($"对拍 Grayscale：不匹配字节 {mismatches}");

        var gray = TimeThree(
            () => Filters.GrayscaleRgba32(source, stride, dstA, stride, Width, Height),
            () => GenericFilters<Rgba32Layout>.Grayscale(source, stride, dstB, stride, Width, Height),
            () => Filters.Grayscale(source, stride, dstC, stride, Width, Height, layout));

        Console.WriteLine($"Grayscale {Width}x{Height}：A 手写 {gray.A:F3} ms / B 泛型 {gray.B:F3} ms / C 通用 {gray.C:F3} ms");
        Console.WriteLine($"  B/A {gray.B / gray.A:F4}   C/A {gray.C / gray.A:F4}");

        Array.Clear(dstA);
        Array.Clear(dstB);
        Array.Clear(dstC);
        var bmismatch = Check(
            () => Filters.BrightnessRgba32(source, stride, dstA, stride, Width, Height, 25),
            () => GenericFilters<Rgba32Layout>.Brightness(source, stride, dstB, stride, Width, Height, 25),
            () => Filters.Brightness(source, stride, dstC, stride, Width, Height, 25, layout),
            dstA, dstB, dstC);
        Console.WriteLine($"对拍 Brightness：不匹配字节 {bmismatch}");

        var bright = TimeThree(
            () => Filters.BrightnessRgba32(source, stride, dstA, stride, Width, Height, 25),
            () => GenericFilters<Rgba32Layout>.Brightness(source, stride, dstB, stride, Width, Height, 25),
            () => Filters.Brightness(source, stride, dstC, stride, Width, Height, 25, layout));

        Console.WriteLine($"Brightness {Width}x{Height}：A 手写 {bright.A:F3} ms / B 泛型 {bright.B:F3} ms / C 通用 {bright.C:F3} ms");
        Console.WriteLine($"  B/A {bright.B / bright.A:F4}   C/A {bright.C / bright.A:F4}");

        var ok = mismatches == 0 && bmismatch == 0;
        Console.WriteLine(ok ? "对拍通过：三版产物逐字节一致" : "对拍失败：产物不一致，计时结论不可用");
        return ok ? 0 : 1;
    }

    private static long Check(Action a, Action b, Action c, byte[] dstA, byte[] dstB, byte[] dstC)
    {
        a();
        b();
        c();
        long mismatch = 0;
        for (var i = 0; i < dstA.Length; i++)
        {
            if (dstA[i] != dstB[i] || dstA[i] != dstC[i]) mismatch++;
        }
        return mismatch;
    }

    /// <summary>三版交替计时：偶数轮 A→B→C，奇数轮 C→B→A，末 6 轮取中位。</summary>
    private static (double A, double B, double C) TimeThree(Action a, Action b, Action c)
    {
        // 预热：让三版都进 Tier1。
        for (var i = 0; i < 3; i++)
        {
            a();
            b();
            c();
        }

        var samplesA = new double[Rounds];
        var samplesB = new double[Rounds];
        var samplesC = new double[Rounds];
        for (var round = 0; round < Rounds; round++)
        {
            var forward = (round & 1) == 0;
            var ta = Measure(forward ? a : c);
            var tb = Measure(b);
            var tc = Measure(forward ? c : a);
            if (forward)
            {
                samplesA[round] = ta;
                samplesB[round] = tb;
                samplesC[round] = tc;
            }
            else
            {
                samplesC[round] = ta;
                samplesB[round] = tb;
                samplesA[round] = tc;
            }
        }

        return (MedianTail(samplesA), MedianTail(samplesB), MedianTail(samplesC));
    }

    private static double Measure(Action body)
    {
        GC.Collect(2, GCCollectionMode.Forced, blocking: true);
        var start = Stopwatch.GetTimestamp();
        body();
        return (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
    }

    private static double MedianTail(double[] samples)
    {
        var tail = samples.AsSpan(Rounds - Tail, Tail).ToArray();
        Array.Sort(tail);
        return tail[tail.Length / 2];
    }
}
