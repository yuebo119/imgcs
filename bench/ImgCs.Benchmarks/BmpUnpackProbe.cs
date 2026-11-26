using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace ImgCs.Benchmarks;

/// <summary>
/// BMP 32 位 BGRA → RGBA 解码展开的三档对照：标量（现生产形态）/ Vector128 / Vector256。
/// 源数据是 BGRA，目标是 RGBA，需要 R↔B 交换并把 alpha=0 抬到 255。
/// 交换属 shuffle 类（AVX2 的 vpshufb 只有 128 位通道粒度），故预期 Vector128 与 Vector256 相近；
/// alpha 抬升属比较类，可在 256 位下做。实测回答哪一档最优。
/// </summary>
internal static class BmpUnpackProbe
{
    public static int Run()
    {
        const int width = 1920;
        const int height = 1080;
        var ok = Run32(width, height);
        if (ok != 0) return ok;
        return Run24(width, height);
    }

    /// <summary>BMP 24 位（判定语料的实际形态）：BGR 三字节 → RGBA 四字节，alpha 恒 255。</summary>
    private static int Run24(int width, int height)
    {
        var srcRowBytes = width * 3;
        var dstRowBytes = width * 4;
        var source = new byte[srcRowBytes * height];
        var random = new Random(0xBEEF);
        random.NextBytes(source);

        var scalar = new byte[dstRowBytes * height];
        var v128 = new byte[dstRowBytes * height];
        var v256 = new byte[dstRowBytes * height];

        Scalar24(source, scalar, width, height);
        Vector24(source, v128, width, height, wide: false);
        Vector24(source, v256, width, height, wide: true);

        if (!scalar.AsSpan().SequenceEqual(v128) || !scalar.AsSpan().SequenceEqual(v256))
        {
            var idx = -1;
            for (var i = 0; i < scalar.Length; i++)
            {
                if (scalar[i] != v128[i] || scalar[i] != v256[i]) { idx = i; break; }
            }

            Console.Error.WriteLine($"BMP 24 位：向量输出与标量不一致，首个差异 {idx}（行内 {idx % dstRowBytes}，第 {idx % dstRowBytes / 4} 像素）");
            var px = (idx % dstRowBytes) / 4;
            var start = Math.Max(0, px - 2);
            Console.Error.WriteLine($"  src[{start * 3}..]: {string.Join(",", source.AsSpan(start * 3, 24).ToArray())}");
            Console.Error.WriteLine($"  scalar:          {string.Join(",", scalar.AsSpan(start * 4, 32).ToArray())}");
            Console.Error.WriteLine($"  v128:            {string.Join(",", v128.AsSpan(start * 4, 32).ToArray())}");
            Console.Error.WriteLine($"  v256:            {string.Join(",", v256.AsSpan(start * 4, 32).ToArray())}");
            var firstDiff256 = -1;
            for (var i = 0; i < scalar.Length; i++)
            {
                if (scalar[i] != v256[i]) { firstDiff256 = i; break; }
            }

            Console.Error.WriteLine($"  v256 首个差异 {firstDiff256}（第 {firstDiff256 % dstRowBytes / 4} 像素）");
            return 1;
        }

        var scalarMs = CaseRunner.MeasureKernel(
            new ActionKernelCase("bmp24.scalar", () => Scalar24(source, scalar, width, height)), warmup: 5, iterations: 15);
        var v128Ms = CaseRunner.MeasureKernel(
            new ActionKernelCase("bmp24.v128", () => Vector24(source, v128, width, height, wide: false)), warmup: 5, iterations: 15);
        var v256Ms = CaseRunner.MeasureKernel(
            new ActionKernelCase("bmp24.v256", () => Vector24(source, v256, width, height, wide: true)), warmup: 5, iterations: 15);

        Console.WriteLine($"BMP 24 位展开 1920×1080：标量 {scalarMs:F3} ms | Vector128 {v128Ms:F3} ms | Vector256 {v256Ms:F3} ms");
        Console.WriteLine($"v128/标量 {scalarMs / v128Ms:F2}x | v256/标量 {scalarMs / v256Ms:F2}x | v256/v128 {v128Ms / v256Ms:F2}x");
        return 0;
    }

    private static void Scalar24(byte[] source, byte[] destination, int width, int height)
    {
        var srcRowBytes = width * 3;
        var dstRowBytes = width * 4;
        for (var y = 0; y < height; y++)
        {
            var s = y * srcRowBytes;
            var d = y * dstRowBytes;
            for (var x = 0; x < width; x++)
            {
                destination[d + x * 4] = source[s + x * 3 + 2];
                destination[d + x * 4 + 1] = source[s + x * 3 + 1];
                destination[d + x * 4 + 2] = source[s + x * 3];
                destination[d + x * 4 + 3] = 255;
            }
        }
    }

    /// <summary>24→32 位展开：每 12 源字节（4 像素）产 16 字节。
    /// 源是 3 字节/像素、目标是 4 字节/像素，只能按 4 像素一组对齐；
    /// Vector256 一次处理 8 像素（两组 4 像素），索引需按跨 256 位写。</summary>
    private static void Vector24(byte[] source, byte[] destination, int width, int height, bool wide)
    {
        var srcRowBytes = width * 3;
        var dstRowBytes = width * 4;
        // 4 像素 = 12 源字节 → 16 目标字节；索引把 (B,G,R) 铺成 (R,G,B,alpha)
        var shuffle = Vector128.Create<byte>([2, 1, 0, 0x80, 5, 4, 3, 0x80, 8, 7, 6, 0x80, 11, 10, 9, 0x80]);
        var alpha = Vector128.Create<byte>([0, 0, 0, 255, 0, 0, 0, 255, 0, 0, 0, 255, 0, 0, 0, 255]);
        // 256 位：第二组 4 像素的源偏移是 12..23，故索引整体 +12
        var shuffle256 = Vector256.Create<byte>(
        [
            2, 1, 0, 0x80, 5, 4, 3, 0x80, 8, 7, 6, 0x80, 11, 10, 9, 0x80,
            14, 13, 12, 0x80, 17, 16, 15, 0x80, 20, 19, 18, 0x80, 23, 22, 21, 0x80,
        ]);
        var alpha256 = Vector256.Create(alpha, alpha);

        for (var y = 0; y < height; y++)
        {
            var s = y * srcRowBytes;
            var d = y * dstRowBytes;
            var x = 0;
            if (wide)
            {
                // 8 像素一组 = 24 源字节。分两次 Vector128 shuffle 再拼 256 位存储：
                // 直接对 256 位向量做跨通道 shuffle 会把第二组的索引语义搞错（实测踩中两次），
                // 而 vpshufb 本身也只有 128 位通道粒度，所以这里按通道各算各的。
                for (; x + 8 <= width; x += 8)
                {
                    var lo = Vector128.LoadUnsafe(ref source[s + x * 3]);
                    var hi = Vector128.LoadUnsafe(ref source[s + x * 3 + 12]);
                    var loExpanded = Vector128.BitwiseOr(Vector128.Shuffle(lo, shuffle), alpha);
                    var hiExpanded = Vector128.BitwiseOr(Vector128.Shuffle(hi, shuffle), alpha);
                    Vector256.StoreUnsafe(Vector256.Create(loExpanded, hiExpanded), ref destination[d + x * 4]);
                }
            }
            else
            {
                for (; x + 4 <= width; x += 4)
                {
                    var v = Vector128.LoadUnsafe(ref source[s + x * 3]);
                    var result = Vector128.BitwiseOr(Vector128.Shuffle(v, shuffle), alpha);
                    Vector128.StoreUnsafe(result, ref destination[d + x * 4]);
                }
            }

            for (; x < width; x++)
            {
                destination[d + x * 4] = source[s + x * 3 + 2];
                destination[d + x * 4 + 1] = source[s + x * 3 + 1];
                destination[d + x * 4 + 2] = source[s + x * 3];
                destination[d + x * 4 + 3] = 255;
            }
        }
    }

    private static int Run32(int width, int height)
    {
        var rowBytes = width * 4;
        var source = new byte[rowBytes * height];
        var random = new Random(0xBEEF);
        random.NextBytes(source);
        // 制造 alpha=0 的样本，覆盖抬升分支
        for (var i = 3; i < source.Length; i += 4096) source[i] = 0;

        var scalar = new byte[rowBytes * height];
        var v128 = new byte[rowBytes * height];
        var v256 = new byte[rowBytes * height];

        Scalar(source, scalar, width, height);
        Vector128Version(source, v128, width, height);
        Vector256Version(source, v256, width, height);

        if (!scalar.AsSpan().SequenceEqual(v128))
        {
            Console.Error.WriteLine("Vector128 与标量输出不一致");
            return 1;
        }

        if (!scalar.AsSpan().SequenceEqual(v256))
        {
            var idx = -1;
            for (var i = 0; i < scalar.Length; i++)
            {
                if (scalar[i] != v256[i]) { idx = i; break; }
            }

            Console.Error.WriteLine($"Vector256 与标量输出不一致，首个差异位置 {idx}（行内偏移 {idx % rowBytes}）");
            if (idx >= 0)
            {
                var start = Math.Max(0, (idx / 16) * 16 - 16);
                Console.Error.WriteLine($"  src[{start}..]: {string.Join(",", source.AsSpan(start, 32).ToArray())}");
                Console.Error.WriteLine($"  scalar:      {string.Join(",", scalar.AsSpan(start, 32).ToArray())}");
                Console.Error.WriteLine($"  v256:        {string.Join(",", v256.AsSpan(start, 32).ToArray())}");
            }

            return 1;
        }

        var scalarMs = CaseRunner.MeasureKernel(
            new ActionKernelCase("bmp.unpack.scalar", () => Scalar(source, scalar, width, height)), warmup: 5, iterations: 15);
        var v128Ms = CaseRunner.MeasureKernel(
            new ActionKernelCase("bmp.unpack.v128", () => Vector128Version(source, v128, width, height)), warmup: 5, iterations: 15);
        var v256Ms = CaseRunner.MeasureKernel(
            new ActionKernelCase("bmp.unpack.v256", () => Vector256Version(source, v256, width, height)), warmup: 5, iterations: 15);

        Console.WriteLine($"BMP 32 位展开 1920×1080：标量 {scalarMs:F3} ms | Vector128 {v128Ms:F3} ms | Vector256 {v256Ms:F3} ms");
        Console.WriteLine($"v128/标量 {scalarMs / v128Ms:F2}x | v256/标量 {scalarMs / v256Ms:F2}x | v256/v128 {v128Ms / v256Ms:F2}x（>1 表示更快）");
        Console.WriteLine($"当前 BMP dec 键约 0.35 ms（整行），本段占其中主要部分");
        return 0;
    }

    private static void Scalar(byte[] source, byte[] destination, int width, int height)
    {
        var rowBytes = width * 4;
        for (var y = 0; y < height; y++)
        {
            var s = source.AsSpan(y * rowBytes, rowBytes);
            var d = destination.AsSpan(y * rowBytes, rowBytes);
            for (var x = 0; x < width; x++)
            {
                var o = x * 4;
                d[o] = s[o + 2];
                d[o + 1] = s[o + 1];
                d[o + 2] = s[o];
                var alpha = s[o + 3];
                d[o + 3] = alpha == 0 ? (byte)255 : alpha;
            }
        }
    }

    private static readonly Vector128<byte> SwapRb128 =
        Vector128.Create<byte>([2, 1, 0, 3, 6, 5, 4, 7, 10, 9, 8, 11, 14, 13, 12, 15]);

    private static void Vector128Version(byte[] source, byte[] destination, int width, int height)
    {
        var rowBytes = width * 4;
        for (var y = 0; y < height; y++)
        {
            ref var srcRef = ref MemoryMarshal.GetReference(source.AsSpan(y * rowBytes, rowBytes));
            ref var dstRef = ref MemoryMarshal.GetReference(destination.AsSpan(y * rowBytes, rowBytes));
            var x = 0;
            for (; x + 16 <= rowBytes; x += 16)
            {
                var v = Vector128.LoadUnsafe(ref srcRef, (nuint)x);
                var swapped = Vector128.Shuffle(v, SwapRb128);
                // alpha=0 → 255：alpha 在每 4 字节的第 3 位
                var alpha = Vector128.Shuffle(swapped, AlphaIndex128);
                var zeroMask = Vector128.Equals(alpha, Vector128<byte>.Zero);
                var fixedAlpha = Vector128.ConditionalSelect(zeroMask, Vector128.Create((byte)255), alpha);
                var result = Vector128.ConditionalSelect(AlphaLane128, fixedAlpha, swapped);
                Vector128.StoreUnsafe(result, ref dstRef, (nuint)x);
            }

            for (; x < rowBytes; x += 4)
            {
                var o = x;
                destination[y * rowBytes + o] = source[y * rowBytes + o + 2];
                destination[y * rowBytes + o + 1] = source[y * rowBytes + o + 1];
                destination[y * rowBytes + o + 2] = source[y * rowBytes + o];
                var a = source[y * rowBytes + o + 3];
                destination[y * rowBytes + o + 3] = a == 0 ? (byte)255 : a;
            }
        }
    }

    private static readonly Vector128<byte> AlphaIndex128 =
        Vector128.Create<byte>([3, 3, 3, 3, 7, 7, 7, 7, 11, 11, 11, 11, 15, 15, 15, 15]);

    private static readonly Vector128<byte> AlphaLane128 =
        Vector128.Create<byte>([0, 0, 0, 255, 0, 0, 0, 255, 0, 0, 0, 255, 0, 0, 0, 255]);

    private static void Vector256Version(byte[] source, byte[] destination, int width, int height)
    {
        // 注意：Vector256.Shuffle 的索引是**跨 256 位**的（.NET 的 API 契约，非 vpshufb 通道内语义），
        // 因此第二通道的索引必须写成 16..31，否则两通道都取第一通道的数据（实测踩中）。
        var rowBytes = width * 4;
        var swap256 = Vector256.Create<byte>(
        [
            2, 1, 0, 3, 6, 5, 4, 7, 10, 9, 8, 11, 14, 13, 12, 15,
            18, 17, 16, 19, 22, 21, 20, 23, 26, 25, 24, 27, 30, 29, 28, 31,
        ]);
        var alphaIndex256 = Vector256.Create<byte>(
        [
            3, 3, 3, 3, 7, 7, 7, 7, 11, 11, 11, 11, 15, 15, 15, 15,
            19, 19, 19, 19, 23, 23, 23, 23, 27, 27, 27, 27, 31, 31, 31, 31,
        ]);
        var alphaLane256 = Vector256.Create(AlphaLane128, AlphaLane128);
        for (var y = 0; y < height; y++)
        {
            ref var srcRef = ref MemoryMarshal.GetReference(source.AsSpan(y * rowBytes, rowBytes));
            ref var dstRef = ref MemoryMarshal.GetReference(destination.AsSpan(y * rowBytes, rowBytes));
            var x = 0;
            for (; x + 32 <= rowBytes; x += 32)
            {
                var v = Vector256.LoadUnsafe(ref srcRef, (nuint)x);
                var swapped = Vector256.Shuffle(v, swap256);
                var alpha = Vector256.Shuffle(swapped, alphaIndex256);
                var zeroMask = Vector256.Equals(alpha, Vector256<byte>.Zero);
                var fixedAlpha = Vector256.ConditionalSelect(zeroMask, Vector256.Create((byte)255), alpha);
                var result = Vector256.ConditionalSelect(alphaLane256, fixedAlpha, swapped);
                Vector256.StoreUnsafe(result, ref dstRef, (nuint)x);
            }

            for (; x < rowBytes; x += 4)
            {
                var o = x;
                destination[y * rowBytes + o] = source[y * rowBytes + o + 2];
                destination[y * rowBytes + o + 1] = source[y * rowBytes + o + 1];
                destination[y * rowBytes + o + 2] = source[y * rowBytes + o];
                var a = source[y * rowBytes + o + 3];
                destination[y * rowBytes + o + 3] = a == 0 ? (byte)255 : a;
            }
        }
    }
}
