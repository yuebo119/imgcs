// 像素形态转换（RGBA32、RGB24、灰度、1 位位图互换）与 alpha 探测。
// SIMD 路径按整组处理，行尾与不支持加速的平台走标量；三档输出逐字节一致。
// Vector256 委托 Vector128：字节级 shuffle 在 AVX2 上只有 128 位通道粒度，跨通道拼装无收益。
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using ImgCs.Core.Simd;

namespace ImgCs.Core.Pixels;

internal static class PixelOps
{
    private static readonly bool UseSimd = SimdCaps.Vector128Accelerated;

    private static Vector128<byte> Mask(ReadOnlySpan<byte> bytes) => Vector128.Create<byte>(bytes);

    private static readonly Vector128<byte> AlphaBytes = Mask([0, 0, 0, 255, 0, 0, 0, 255, 0, 0, 0, 255, 0, 0, 0, 255]);

    /// <summary>每像素保留 G、B 槽（灰度判定用）。</summary>
    private static readonly Vector128<byte> GrayCompareMask = Mask([0, 255, 255, 0, 0, 255, 255, 0, 0, 255, 255, 0, 0, 255, 255, 0]);

    /// <summary>4 像素的 R 通道落在低 4 字节。</summary>
    private static readonly Vector128<byte> TakeRed = Mask([0, 4, 8, 12, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80]);

    /// <summary>4 字节一组的 R 复制到该像素全部通道（灰度比较用）。</summary>
    private static readonly Vector128<byte> SpreadRed = Mask([0, 0, 0, 0, 4, 4, 4, 4, 8, 8, 8, 8, 12, 12, 12, 12]);

    /// <summary>RGBA→RGB：低 12 字节为 4 像素的 RGB。</summary>
    private static readonly Vector128<byte> DropAlpha = Mask([0, 1, 2, 4, 5, 6, 8, 9, 10, 12, 13, 14, 0x80, 0x80, 0x80, 0x80]);

    /// <summary>RGBA→BGR：低 12 字节为 4 像素的 BGR。</summary>
    private static readonly Vector128<byte> DropAlphaSwapped = Mask([2, 1, 0, 6, 5, 4, 10, 9, 8, 14, 13, 12, 0x80, 0x80, 0x80, 0x80]);

    /// <summary>RGB→RGBA（不换序）：每像素 3 字节加 alpha 槽。</summary>
    private static readonly Vector128<byte> RgbQuads = Mask([0, 1, 2, 0x80, 3, 4, 5, 0x80, 6, 7, 8, 0x80, 9, 10, 11, 0x80]);

    /// <summary>BGR→RGBA（换序）：TGA 存储序。</summary>
    private static readonly Vector128<byte> BgrQuads = Mask([2, 1, 0, 0x80, 5, 4, 3, 0x80, 8, 7, 6, 0x80, 11, 10, 9, 0x80]);

    private static readonly Vector128<byte> GrayQuadsA = Mask([0, 0, 0, 0x80, 1, 1, 1, 0x80, 2, 2, 2, 0x80, 3, 3, 3, 0x80]);

    /// <summary>RGBA→BGRA：交换每像素首末通道，alpha 原位保留（4 像素一组，16 字节全有效）。</summary>
    private static readonly Vector128<byte> SwapRedBlue = Mask([2, 1, 0, 3, 6, 5, 4, 7, 10, 9, 8, 11, 14, 13, 12, 15]);

    /// <summary>P4 单字节展开表：256 项 × 8 像素 × 4 字节，1 为黑、0 为白。8 KB 常驻 L1，替代逐位 SIMD 展开。</summary>
    private static readonly byte[] BitExpandTable = BuildBitExpandTable();

    private static byte[] BuildBitExpandTable()
    {
        var table = new byte[256 * 32];
        for (var value = 0; value < 256; value++)
        {
            for (var bit = 0; bit < 8; bit++)
            {
                var channel = ((value >> (7 - bit)) & 1) == 1 ? (byte)0 : (byte)255;
                var offset = value * 32 + bit * 4;
                table[offset] = channel;
                table[offset + 1] = channel;
                table[offset + 2] = channel;
                table[offset + 3] = 255;
            }
        }

        return table;
    }

    /// <summary>任一像素 alpha 不为 255 返回 true。</summary>
    public static bool HasAlpha(ReadOnlySpan<byte> rgba, int stride, int width, int height) =>
        UseSimd ? HasAlphaVector128(rgba, stride, width, height) : HasAlphaScalar(rgba, stride, width, height);

    public static bool HasAlphaScalar(ReadOnlySpan<byte> rgba, int stride, int width, int height)
    {
        for (var y = 0; y < height; y++)
        {
            var row = rgba.Slice(y * stride, width * 4);
            for (var x = 3; x < row.Length; x += 4)
            {
                if (row[x] != 255) return true;
            }
        }

        return false;
    }

    public static bool HasAlphaVector128(ReadOnlySpan<byte> rgba, int stride, int width, int height)
    {
        var rowBytes = width * 4;
        for (var y = 0; y < height; y++)
        {
            var row = rgba.Slice(y * stride, rowBytes);
            ref var start = ref MemoryMarshal.GetReference(row);
            var x = 0;
            for (; x + 16 <= rowBytes; x += 16)
            {
                if (!Vector128.EqualsAll(Vector128.LoadUnsafe(ref start, (nuint)x) & AlphaBytes, AlphaBytes)) return true;
            }

            for (; x < rowBytes; x += 4)
            {
                if (row[x + 3] != 255) return true;
            }
        }

        return false;
    }

    /// <summary>灰度与不透明两项判定，编码侧自适应色彩用。</summary>
    public static (bool AllGray, bool AllOpaque) ScanGrayAndAlpha(ReadOnlySpan<byte> rgba, int stride, int width, int height) =>
        UseSimd ? ScanGrayAndAlphaVector128(rgba, stride, width, height) : ScanGrayAndAlphaScalar(rgba, stride, width, height);

    public static (bool AllGray, bool AllOpaque) ScanGrayAndAlphaScalar(ReadOnlySpan<byte> rgba, int stride, int width, int height)
    {
        var gray = true;
        var opaque = true;
        for (var y = 0; y < height; y++)
        {
            var row = rgba.Slice(y * stride, width * 4);
            for (var x = 0; x < width; x++)
            {
                var p = x * 4;
                if (row[p] != row[p + 1] || row[p] != row[p + 2]) gray = false;
                if (row[p + 3] != 255) opaque = false;
                if (!gray && !opaque) return (false, false);
            }
        }

        return (gray, opaque);
    }

    public static (bool AllGray, bool AllOpaque) ScanGrayAndAlphaVector128(ReadOnlySpan<byte> rgba, int stride, int width, int height)
    {
        var rowBytes = width * 4;
        var gray = true;
        var opaque = true;
        for (var y = 0; y < height && (gray || opaque); y++)
        {
            var row = rgba.Slice(y * stride, rowBytes);
            ref var start = ref MemoryMarshal.GetReference(row);
            var x = 0;
            for (; x + 16 <= rowBytes && (gray || opaque); x += 16)
            {
                var v = Vector128.LoadUnsafe(ref start, (nuint)x);
                if (gray && !Vector128.EqualsAll(v & GrayCompareMask, Vector128.Shuffle(v, SpreadRed) & GrayCompareMask)) gray = false;
                if (opaque && !Vector128.EqualsAll(v & AlphaBytes, AlphaBytes)) opaque = false;
            }

            for (; x < rowBytes; x += 4)
            {
                if (gray && (row[x] != row[x + 1] || row[x] != row[x + 2])) gray = false;
                if (opaque && row[x + 3] != 255) opaque = false;
                if (!gray && !opaque) return (false, false);
            }
        }

        return (gray, opaque);
    }

    /// <summary>整图 alpha 是否全为 255（只查 alpha，比 ScanGrayAndAlpha 少一组灰度比较）。
    /// 纯字节比较不受「128 位 shuffle 通道粒度」限制，因此这里用 Vector256：32 字节一批（8 像素）。
    /// 实测（--kernel alpha-scan，1920×1080 PhotoLike）：标量 0.974 ms、Vector128 0.267 ms、
    /// Vector256 0.131 ms（对标量 7.42×、对 Vector128 2.03×）。</summary>
    public static bool IsOpaque(ReadOnlySpan<byte> rgba, int stride, int width, int height)
    {
        var rowBytes = width * 4;
        var mask = Vector256.Create(AlphaBytes, AlphaBytes);
        for (var y = 0; y < height; y++)
        {
            var row = rgba.Slice(y * stride, rowBytes);
            ref var start = ref MemoryMarshal.GetReference(row);
            var x = 0;
            for (; x + 32 <= rowBytes; x += 32)
            {
                var v = Vector256.LoadUnsafe(ref start, (nuint)x);
                if (!Vector256.EqualsAll(v & mask, mask)) return false;
            }

            for (; x + 16 <= rowBytes; x += 16)
            {
                var v = Vector128.LoadUnsafe(ref start, (nuint)x);
                if (!Vector128.EqualsAll(v & AlphaBytes, AlphaBytes)) return false;
            }

            for (; x < rowBytes; x += 4)
            {
                if (row[x + 3] != 255) return false;
            }
        }

        return true;
    }

    /// <summary>RGBA 转 RGB24。</summary>
    public static void RgbaToRgb(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height)
    {
        if (UseSimd) RgbaToRgbVector128(source, sourceStride, destination, destinationStride, width, height, false);
        else RgbaToRgbScalar(source, sourceStride, destination, destinationStride, width, height, false);
    }

    /// <summary>RGBA 转 RGB24，同时报告整图是否全灰、是否全不透明。
    /// 与「先 ScanGrayAndAlpha 再 RgbaToRgb」等价，但整图只读一遍（源数据只搬运一次）。</summary>
    public static (bool AllGray, bool AllOpaque) RgbaToRgbAndScan(
        ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height)
    {
        if (!UseSimd)
        {
            var (grayScalar, opaqueScalar) = ScanGrayAndAlphaScalar(source, sourceStride, width, height);
            RgbaToRgbScalar(source, sourceStride, destination, destinationStride, width, height, false);
            return (grayScalar, opaqueScalar);
        }

        var gray = true;
        var opaque = true;
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * 4);
            var target = destination.Slice(y * destinationStride, width * 3);
            ref var srcRef = ref MemoryMarshal.GetReference(row);
            ref var dstRef = ref MemoryMarshal.GetReference(target);
            var x = 0;

            for (; x + 8 <= width; x += 4)
            {
                var v = Vector128.LoadUnsafe(ref srcRef, (nuint)(x * 4));
                if (gray && !Vector128.EqualsAll(v & GrayCompareMask, Vector128.Shuffle(v, SpreadRed) & GrayCompareMask)) gray = false;
                if (opaque && !Vector128.EqualsAll(v & AlphaBytes, AlphaBytes)) opaque = false;
                Unsafe.WriteUnaligned(ref Unsafe.Add(ref dstRef, x * 3), Vector128.Shuffle(v, DropAlpha));
            }

            for (; x < width; x++)
            {
                var p = x * 4;
                if (gray && (row[p] != row[p + 1] || row[p] != row[p + 2])) gray = false;
                if (opaque && row[p + 3] != 255) opaque = false;
                target[x * 3] = row[p];
                target[x * 3 + 1] = row[p + 1];
                target[x * 3 + 2] = row[p + 2];
            }
        }

        return (gray, opaque);
    }

    /// <summary>RGBA 转 BGR24（TGA 存储序）。</summary>
    public static void RgbaToBgr(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height)
    {
        if (UseSimd) RgbaToRgbVector128(source, sourceStride, destination, destinationStride, width, height, true);
        else RgbaToRgbScalar(source, sourceStride, destination, destinationStride, width, height, true);
    }

    public static void RgbaToRgbScalar(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height, bool swapRedBlue)
    {
        var first = swapRedBlue ? 2 : 0;
        var third = swapRedBlue ? 0 : 2;
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * 4);
            var target = destination.Slice(y * destinationStride, width * 3);
            for (var x = 0; x < width; x++)
            {
                target[x * 3] = row[x * 4 + first];
                target[x * 3 + 1] = row[x * 4 + 1];
                target[x * 3 + 2] = row[x * 4 + third];
            }
        }
    }

    public static void RgbaToRgbVector128(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height, bool swapRedBlue)
    {
        var shuffle = swapRedBlue ? DropAlphaSwapped : DropAlpha;
        var first = swapRedBlue ? 2 : 0;
        var third = swapRedBlue ? 0 : 2;
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * 4);
            var target = destination.Slice(y * destinationStride, width * 3);
            ref var srcRef = ref MemoryMarshal.GetReference(row);
            ref var dstRef = ref MemoryMarshal.GetReference(target);
            var x = 0;

            // 16 字节写覆盖 12 字节有效数据，行内后续组覆盖残留；只处理到距行尾 ≥8 像素处
            for (; x + 8 <= width; x += 4)
            {
                var rgb = Vector128.Shuffle(Vector128.LoadUnsafe(ref srcRef, (nuint)(x * 4)), shuffle);
                Unsafe.WriteUnaligned(ref Unsafe.Add(ref dstRef, x * 3), rgb);
            }

            for (; x < width; x++)
            {
                target[x * 3] = row[x * 4 + first];
                target[x * 3 + 1] = row[x * 4 + 1];
                target[x * 3 + 2] = row[x * 4 + third];
            }
        }
    }

    /// <summary>RGBA 转 BGRA（TGA 32 位存储序，alpha 原位保留）。</summary>
    public static void RgbaToBgra(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height)
    {
        if (UseSimd) RgbaToBgraVector128(source, sourceStride, destination, destinationStride, width, height);
        else RgbaToBgraScalar(source, sourceStride, destination, destinationStride, width, height);
    }

    public static void RgbaToBgraScalar(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height)
    {
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * 4);
            var target = destination.Slice(y * destinationStride, width * 4);
            for (var x = 0; x < width; x++)
            {
                var p = x * 4;
                target[p] = row[p + 2];
                target[p + 1] = row[p + 1];
                target[p + 2] = row[p];
                target[p + 3] = row[p + 3];
            }
        }
    }

    public static void RgbaToBgraVector128(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height)
    {
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * 4);
            var target = destination.Slice(y * destinationStride, width * 4);
            ref var srcRef = ref MemoryMarshal.GetReference(row);
            ref var dstRef = ref MemoryMarshal.GetReference(target);
            var x = 0;
            for (; x + 4 <= width; x += 4)
            {
                Vector128.StoreUnsafe(Vector128.Shuffle(Vector128.LoadUnsafe(ref srcRef, (nuint)(x * 4)), SwapRedBlue), ref dstRef, (nuint)(x * 4));
            }

            for (; x < width; x++)
            {
                var p = x * 4;
                target[p] = row[p + 2];
                target[p + 1] = row[p + 1];
                target[p + 2] = row[p];
                target[p + 3] = row[p + 3];
            }
        }
    }

    /// <summary>RGBA 取 R 通道为 8 位灰度。</summary>
    public static void RgbaToGray(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height)
    {
        if (UseSimd) RgbaToGrayVector128(source, sourceStride, destination, destinationStride, width, height);
        else RgbaToGrayScalar(source, sourceStride, destination, destinationStride, width, height);
    }

    public static void RgbaToGrayScalar(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height)
    {
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * 4);
            var target = destination.Slice(y * destinationStride, width);
            for (var x = 0; x < width; x++) target[x] = row[x * 4];
        }
    }

    public static void RgbaToGrayVector128(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height)
    {
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * 4);
            var target = destination.Slice(y * destinationStride, width);
            ref var srcRef = ref MemoryMarshal.GetReference(row);
            ref var dstRef = ref MemoryMarshal.GetReference(target);
            var x = 0;
            for (; x + 4 <= width; x += 4)
            {
                var red = Vector128.Shuffle(Vector128.LoadUnsafe(ref srcRef, (nuint)(x * 4)), TakeRed);
                Unsafe.WriteUnaligned(ref Unsafe.Add(ref dstRef, x), red.AsUInt32().ToScalar());
            }

            for (; x < width; x++) target[x] = row[x * 4];
        }
    }

    /// <summary>8 位灰度展开为 RGBA，alpha 置 255。</summary>
    public static void GrayToRgba(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height)
    {
        if (UseSimd) GrayToRgbaVector128(source, sourceStride, destination, destinationStride, width, height);
        else GrayToRgbaScalar(source, sourceStride, destination, destinationStride, width, height);
    }

    public static void GrayToRgbaScalar(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height)
    {
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width);
            var target = destination.Slice(y * destinationStride, width * 4);
            for (var x = 0; x < width; x++)
            {
                var value = row[x];
                target[x * 4] = value;
                target[x * 4 + 1] = value;
                target[x * 4 + 2] = value;
                target[x * 4 + 3] = 255;
            }
        }
    }

    public static void GrayToRgbaVector128(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height)
    {
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width);
            var target = destination.Slice(y * destinationStride, width * 4);
            ref var srcRef = ref MemoryMarshal.GetReference(row);
            ref var dstRef = ref MemoryMarshal.GetReference(target);
            var x = 0;
            for (; x + 4 <= width; x += 4)
            {
                var packed = Vector128.CreateScalar(Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref srcRef, x)));
                Vector128.StoreUnsafe(Vector128.Shuffle(packed.AsByte(), GrayQuadsA) | AlphaBytes, ref dstRef, (nuint)(x * 4));
            }

            for (; x < width; x++)
            {
                var value = row[x];
                target[x * 4] = value;
                target[x * 4 + 1] = value;
                target[x * 4 + 2] = value;
                target[x * 4 + 3] = 255;
            }
        }
    }

    /// <summary>24 位像素展开为 RGBA，alpha 置 255；swapRedBlue 交换首末通道。</summary>
    public static void Rgb24ToRgba(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height, bool swapRedBlue)
    {
        if (UseSimd) Rgb24ToRgbaVector128(source, sourceStride, destination, destinationStride, width, height, swapRedBlue);
        else Rgb24ToRgbaScalar(source, sourceStride, destination, destinationStride, width, height, swapRedBlue);
    }

    public static void Rgb24ToRgbaScalar(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height, bool swapRedBlue)
    {
        var first = swapRedBlue ? 2 : 0;
        var third = swapRedBlue ? 0 : 2;
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * 3);
            var target = destination.Slice(y * destinationStride, width * 4);
            for (var x = 0; x < width; x++)
            {
                target[x * 4] = row[x * 3 + first];
                target[x * 4 + 1] = row[x * 3 + 1];
                target[x * 4 + 2] = row[x * 3 + third];
                target[x * 4 + 3] = 255;
            }
        }
    }

    public static void Rgb24ToRgbaVector128(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height, bool swapRedBlue)
    {
        var shuffle = swapRedBlue ? BgrQuads : RgbQuads;
        var first = swapRedBlue ? 2 : 0;
        var third = swapRedBlue ? 0 : 2;
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * 3);
            var target = destination.Slice(y * destinationStride, width * 4);
            ref var srcRef = ref MemoryMarshal.GetReference(row);
            ref var dstRef = ref MemoryMarshal.GetReference(target);
            var x = 0;
            // 8 像素一批：两次 128 位 shuffle 后合成 256 位一次存储。
            // shuffle 本身只有 128 位通道粒度，但存储可以合并（--kernel bmp-unpack 实测 1.18× 于 4 像素/批）。
            if (SimdCaps.Vector256Accelerated)
            {
                for (; x + 10 <= width; x += 8)
                {
                    var lo = Vector128.LoadUnsafe(ref srcRef, (nuint)(x * 3));
                    var hi = Vector128.LoadUnsafe(ref srcRef, (nuint)(x * 3 + 12));
                    var loOut = Vector128.Shuffle(lo, shuffle) | AlphaBytes;
                    var hiOut = Vector128.Shuffle(hi, shuffle) | AlphaBytes;
                    Vector256.StoreUnsafe(Vector256.Create(loOut, hiOut), ref dstRef, (nuint)(x * 4));
                }
            }

            for (; x + 6 <= width; x += 4)
            {
                var four = Vector128.LoadUnsafe(ref srcRef, (nuint)(x * 3));
                Vector128.StoreUnsafe(Vector128.Shuffle(four, shuffle) | AlphaBytes, ref dstRef, (nuint)(x * 4));
            }

            for (; x < width; x++)
            {
                target[x * 4] = row[x * 3 + first];
                target[x * 4 + 1] = row[x * 3 + 1];
                target[x * 4 + 2] = row[x * 3 + third];
                target[x * 4 + 3] = 255;
            }
        }
    }

    /// <summary>P4 位图（高位先出）展开为 RGBA，1 为黑、0 为白。</summary>
    public static void Expand1BitToRgba(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height)
    {
        if (UseSimd) Expand1BitToRgbaVector128(source, sourceStride, destination, destinationStride, width, height);
        else Expand1BitToRgbaScalar(source, sourceStride, destination, destinationStride, width, height);
    }

    public static void Expand1BitToRgbaScalar(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height)
    {
        var rowBytes = (width + 7) / 8;
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, rowBytes);
            var target = destination.Slice(y * destinationStride, width * 4);
            for (var x = 0; x < width; x++)
            {
                var value = ((row[x >> 3] >> (7 - (x & 7))) & 1) == 1 ? (byte)0 : (byte)255;
                target[x * 4] = value;
                target[x * 4 + 1] = value;
                target[x * 4 + 2] = value;
                target[x * 4 + 3] = 255;
            }
        }
    }

    public static void Expand1BitToRgbaVector128(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height)
    {
        var rowBytes = (width + 7) / 8;
        ref var table = ref MemoryMarshal.GetArrayDataReference(BitExpandTable);
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, rowBytes);
            var target = destination.Slice(y * destinationStride, width * 4);
            ref var dstRef = ref MemoryMarshal.GetReference(target);
            var x = 0;
            if (SimdCaps.Vector256Accelerated)
            {
                for (; x + 8 <= width; x += 8)
                {
                    Vector256.StoreUnsafe(Vector256.LoadUnsafe(ref table, (nuint)(row[x >> 3] * 32)), ref dstRef, (nuint)(x * 4));
                }
            }
            else
            {
                for (; x + 8 <= width; x += 8)
                {
                    ref var entry = ref Unsafe.Add(ref table, row[x >> 3] * 32);
                    Vector128.StoreUnsafe(Vector128.LoadUnsafe(ref entry), ref dstRef, (nuint)(x * 4));
                    Vector128.StoreUnsafe(Vector128.LoadUnsafe(ref entry, 16), ref dstRef, (nuint)(x * 4 + 16));
                }
            }

            for (; x < width; x++)
            {
                var value = ((row[x >> 3] >> (7 - (x & 7))) & 1) == 1 ? (byte)0 : (byte)255;
                target[x * 4] = value;
                target[x * 4 + 1] = value;
                target[x * 4 + 2] = value;
                target[x * 4 + 3] = 255;
            }
        }
    }

    // ── 16 位输出布局（ADR-018） ──────────────────────────────────────────────
    // 8 位升 16 位用 v * 257（等价 v * 65535 / 255），把 0..255 精确铺满 0..65535；
    // 反向的 16 位降 8 位沿用 (v + 128) / 257（FR-D-08），两个方向互逆。
    //
    // 向量化（T-O05）：升位是逐字节线性映射，16 字节源一次装载、分低/高两半加宽为 ushort、
    // 一次乘（×257）、一次写。Rgba64 连续布局直接 WidenLower/WidenUpper；Rgb48 先用字节域
    // Shuffle 压掉每像素第 4 个 alpha 再加宽。Gray16 只取 R 通道，是步长 4 的字节 gather，
    // shuffle 链成本高于标量的带宽级 strided 读+写（实测约 0.20×），保留纯标量。无 SIMD 时回退标量。

    /// <summary>RGBA8 升位为 RGBA64（每通道 16 位无符号，小端）。</summary>
    public static void RgbaToRgba64(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height)
    {
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * 4);
            var target = destination.Slice(y * destinationStride, width * 8);
            if (UseSimd) RgbaToRgba64Vector(row, target);
            else RgbaToRgba64Scalar(row, target);
        }
    }

    private static void RgbaToRgba64Vector(ReadOnlySpan<byte> row, Span<byte> target)
    {
        ref var srcRef = ref MemoryMarshal.GetReference(row);
        ref var dstU16 = ref Unsafe.As<byte, ushort>(ref MemoryMarshal.GetReference(target));
        var widen = Vector128.Create((ushort)257);
        var i = 0;
        for (; i + 16 <= row.Length; i += 16)
        {
            // 16 字节源低/高各 8 字节分别加宽为 8 个 ushort，*257 后写对应位置。
            var bytes = Vector128.LoadUnsafe(ref srcRef, (nuint)i);
            var lo = Vector128.Multiply(Vector128.WidenLower(bytes), widen);
            var hi = Vector128.Multiply(Vector128.WidenUpper(bytes), widen);
            Vector128.StoreUnsafe(lo, ref dstU16, (nuint)i);
            Vector128.StoreUnsafe(hi, ref dstU16, (nuint)(i + 8));
        }

        for (; i < row.Length; i++)
        {
            Unsafe.Add(ref dstU16, i) = (ushort)(row[i] * 257);
        }
    }

    private static void RgbaToRgba64Scalar(ReadOnlySpan<byte> row, Span<byte> target)
    {
        ref var dstRef = ref MemoryMarshal.GetReference(target);
        for (var i = 0; i < row.Length; i++)
        {
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref dstRef, i * 2), (ushort)(row[i] * 257));
        }
    }

    /// <summary>RGBA8 升位为 RGB48（每通道 16 位无符号，小端，丢弃 alpha）。</summary>
    public static void RgbaToRgb48(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height)
    {
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * 4);
            var target = destination.Slice(y * destinationStride, width * 6);
            if (UseSimd) RgbaToRgb48Vector(row, target);
            else RgbaToRgb48Scalar(row, target);
        }
    }

    private static void RgbaToRgb48Vector(ReadOnlySpan<byte> row, Span<byte> target)
    {
        ref var srcRef = ref MemoryMarshal.GetReference(row);
        ref var dstU16 = ref Unsafe.As<byte, ushort>(ref MemoryMarshal.GetReference(target));
        var widen = Vector128.Create((ushort)257);
        // 4 像素一组：16 字节源在字节域 shuffle 取 12 个有效字节（丢弃每像素第 4 个 alpha），
        // 再分低/高两半加宽为 ushort，*257 后写出 12 个 ushort（24 字节）。
        var compactMask = Vector128.Create((byte)0, 1, 2, 4, 5, 6, 8, 9, 10, 12, 13, 14, 0, 0, 0, 0);
        var count = row.Length / 4;
        var px = 0;
        for (; px + 4 <= count; px += 4)
        {
            var bytes = Vector128.LoadUnsafe(ref srcRef, (nuint)(px * 4));
            var compact = Vector128.Shuffle(bytes, compactMask);
            var lo = Vector128.Multiply(Vector128.WidenLower(compact), widen);   // ushort 0..7
            var hi = Vector128.Multiply(Vector128.WidenUpper(compact), widen);   // ushort 8..11 有效
            Vector128.StoreUnsafe(lo, ref dstU16, (nuint)(px * 3));
            hi.GetLower().StoreUnsafe(ref dstU16, (nuint)(px * 3 + 8));
        }

        for (; px < count; px++)
        {
            var p = px * 4;
            var q = px * 3;
            Unsafe.Add(ref dstU16, q) = (ushort)(row[p] * 257);
            Unsafe.Add(ref dstU16, q + 1) = (ushort)(row[p + 1] * 257);
            Unsafe.Add(ref dstU16, q + 2) = (ushort)(row[p + 2] * 257);
        }
    }

    private static void RgbaToRgb48Scalar(ReadOnlySpan<byte> row, Span<byte> target)
    {
        ref var dstRef = ref MemoryMarshal.GetReference(target);
        for (var x = 0; x < row.Length / 4; x++)
        {
            var p = x * 4;
            var q = x * 6;
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref dstRef, q), (ushort)(row[p] * 257));
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref dstRef, q + 2), (ushort)(row[p + 1] * 257));
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref dstRef, q + 4), (ushort)(row[p + 2] * 257));
        }
    }

    /// <summary>RGBA8 取 R 通道升位为 16 位灰度（小端）。</summary>
    public static void RgbaToGray16(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height)
    {
        // Gray16 只取 R 通道（步长 4 的字节 gather），向量化 shuffle 链成本高于标量带宽级
        // strided 读+写（实测约 0.20×），故保留纯标量。
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * sourceStride, width * 4);
            var target = destination.Slice(y * destinationStride, width * 2);
            RgbaToGray16Scalar(row, target);
        }
    }

    private static void RgbaToGray16Scalar(ReadOnlySpan<byte> row, Span<byte> target)
    {
        ref var dstRef = ref MemoryMarshal.GetReference(target);
        for (var x = 0; x < row.Length / 4; x++)
        {
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref dstRef, x * 2), (ushort)(row[x * 4] * 257));
        }
    }
}
