// VP8 输出：亮度转储、色度上采样与 YUV→RGBA 的向量转换。
using System.Buffers;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using ImgCs.Primitives.Memory;

namespace ImgCs.Codecs.Webp.Vp8;

internal sealed partial class Vp8Decoder
{
    private void EmitRgba(Span<byte> rgba, int stride)
    {
        if (PhaseTrace)
        {
            var dump = new byte[_width * _height];
            for (var y = 0; y < _height; y++)
            {
                Array.Copy(_y, (y + 1) * _yStride + 1, dump, y * _width, _width);
            }

            DumpY = dump;
        }

        var chromaWidth = _mbColumns * 8;
        var chromaHeight = _mbRows * 8;
        // 多留 16 字节，SIMD 载入按 16 字节宽读不越界。
        var uRow0 = ArrayPool<byte>.Shared.Rent(_width + 16);
        var uRow1 = ArrayPool<byte>.Shared.Rent(_width + 16);
        var vRow0 = ArrayPool<byte>.Shared.Rent(_width + 16);
        var vRow1 = ArrayPool<byte>.Shared.Rent(_width + 16);
        try
        {
            var cachedChromaRow = int.MinValue;
            for (var y = 0; y < _height; y++)
            {
                // 行级色度坐标：cy = 2y-1，y0/fy/y1 整行不变；y0 每两到三行才推进一次。
                var cy = 2 * y - 1;
                var y0 = cy >= 0 ? cy >> 2 : 0;
                var fy = cy >= 0 ? cy & 3 : 0;
                var y1 = Math.Min(y0 + 1, chromaHeight - 1);
                y0 = Math.Min(y0, chromaHeight - 1);

                if (y0 != cachedChromaRow)
                {
                    HorizontalUpsample(_u, (y0 + 1) * _uvStride + 1, uRow0, _width, chromaWidth);
                    HorizontalUpsample(_u, (y1 + 1) * _uvStride + 1, uRow1, _width, chromaWidth);
                    HorizontalUpsample(_v, (y0 + 1) * _uvStride + 1, vRow0, _width, chromaWidth);
                    HorizontalUpsample(_v, (y1 + 1) * _uvStride + 1, vRow1, _width, chromaWidth);
                    cachedChromaRow = y0;
                }

                var lumaRow = (y + 1) * _yStride + 1;
                var row = rgba.Slice(y * stride, _width * 4);
                YuvToRgba(
                    _y.AsSpan(lumaRow, _width),
                    uRow0.AsSpan(0, _width),
                    uRow1.AsSpan(0, _width),
                    vRow0.AsSpan(0, _width),
                    vRow1.AsSpan(0, _width),
                    fy,
                    row,
                    _width);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(uRow0);
            ArrayPool<byte>.Shared.Return(uRow1);
            ArrayPool<byte>.Shared.Return(vRow0);
            ArrayPool<byte>.Shared.Return(vRow1);
        }
    }

    /// <summary>
    /// 色度水平插值（1/4 步长，双线性）：cx = 2x-1 ⇒ x0 = (x-1)>>1、fx 在 1/3 间交替，x=0 特例为 0/0。
    /// 结果只依赖色度行与 x，按行缓存后垂直插值每行只做一次乘加。
    /// 相邻两个输出共用同一对源样本，权重在 3:1 与 1:3 间交替，故一次算 16 个输出。
    /// </summary>
    private static void HorizontalUpsample(byte[] plane, int rowBase, byte[] destination, int width, int chromaWidth)
    {
        if (!PreferVector128 && Vector256.IsHardwareAccelerated && Ssse3.IsSupported)
        {
            HorizontalUpsampleVector256(plane, rowBase, destination, width, chromaWidth);
            return;
        }

        if (Vector128.IsHardwareAccelerated)
        {
            HorizontalUpsampleVector128(plane, rowBase, destination, width, chromaWidth);
            return;
        }

        HorizontalUpsampleScalar(plane, rowBase, destination, width, chromaWidth);
    }

    /// <summary>源样本按位复制成相邻对：[p0,p0,p1,p1,…,p7,p7]。</summary>
    private static readonly Vector128<byte> DuplicatePair = Vector128.Create<byte>(
        (ReadOnlySpan<byte>)[0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7]);

    /// <summary>奇数输出（x=2k+1，fx=1）对 p[k] 的权重。</summary>
    private static readonly Vector256<ushort> WeightFirst = Vector256.Create<ushort>(
        (ReadOnlySpan<ushort>)[3, 1, 3, 1, 3, 1, 3, 1, 3, 1, 3, 1, 3, 1, 3, 1]);

    /// <summary>偶数输出（x=2k+2，fx=3）对 p[k+1] 的权重，与 <see cref="WeightFirst"/> 互补。</summary>
    private static readonly Vector256<ushort> WeightSecond = Vector256.Create<ushort>(
        (ReadOnlySpan<ushort>)[1, 3, 1, 3, 1, 3, 1, 3, 1, 3, 1, 3, 1, 3, 1, 3]);

    private static readonly Vector256<ushort> Round2 = Vector256.Create((ushort)2);

    private static void HorizontalUpsampleVector256(byte[] plane, int rowBase, byte[] destination, int width, int chromaWidth)
    {
        destination[0] = plane[rowBase];
        var available = plane.Length - rowBase;
        var x = 1;
        var k = 0;

        // 一批 8 个源样本产 16 个输出；宽读 16 字节，故要求 k+16 在行缓冲内
        for (; x + 15 <= width && k + 16 <= available && k + 9 <= chromaWidth; k += 8, x += 16)
        {
            var raw = System.Runtime.CompilerServices.Unsafe.ReadUnaligned<Vector128<byte>>(
                ref plane[rowBase + k]);
            var rawNext = System.Runtime.CompilerServices.Unsafe.ReadUnaligned<Vector128<byte>>(
                ref plane[rowBase + k + 1]);
            var current = Avx2.ConvertToVector256Int16(Ssse3.Shuffle(raw, DuplicatePair)).AsUInt16();
            var next = Avx2.ConvertToVector256Int16(Ssse3.Shuffle(rawNext, DuplicatePair)).AsUInt16();
            var sum = Vector256.Add(
                Vector256.Add(
                    Vector256.Multiply(current, WeightFirst), Vector256.Multiply(next, WeightSecond)),
                Round2);
            var result = Vector256.ShiftRightLogical(sum, 2);
            var packed = Vector256.Narrow(result, result).GetLower();
            packed.CopyTo(destination.AsSpan(x, 16));
        }

        for (; x < width; x++)
        {
            var x0 = (x - 1) >> 1;
            var fx = (x & 1) != 0 ? 1 : 3;
            var x1 = Math.Min(x0 + 1, chromaWidth - 1);
            if (x0 >= chromaWidth) x0 = chromaWidth - 1;
            destination[x] = (byte)((plane[rowBase + x0] * (4 - fx) + plane[rowBase + x1] * fx + 2) >> 2);
        }
    }

    /// <summary>标量路径（回退与正确性基准）。</summary>
    private static void HorizontalUpsampleScalar(byte[] plane, int rowBase, byte[] destination, int width, int chromaWidth)
    {
        for (var x = 0; x < width; x++)
        {
            var x0 = x == 0 ? 0 : (x - 1) >> 1;
            var fx = x == 0 ? 0 : (x & 1) != 0 ? 1 : 3;
            var x1 = Math.Min(x0 + 1, chromaWidth - 1);
            if (x0 >= chromaWidth) x0 = chromaWidth - 1;
            destination[x] = (byte)((plane[rowBase + x0] * (4 - fx) + plane[rowBase + x1] * fx + 2) >> 2);
        }
    }

    /// <summary>
    /// VP8 的 YUV → RGBA（BT.601 TV 范围，8 位定点：298/409/100/208/516，含 Y-16 偏移）。
    /// 垂直色度插值在向量域内完成（省掉中间行缓冲的写回与重读），
    /// Vector256 算 8 像素，两级 Narrow 饱和打包，4 像素一组交织。
    /// </summary>
    private static void YuvToRgba(
        ReadOnlySpan<byte> y,
        ReadOnlySpan<byte> uTop,
        ReadOnlySpan<byte> uBottom,
        ReadOnlySpan<byte> vTop,
        ReadOnlySpan<byte> vBottom,
        int fy,
        Span<byte> destination,
        int pixelCount)
    {
        var interleave = Vector128.Create<byte>((ReadOnlySpan<byte>)[0, 4, 8, 12, 1, 5, 9, 13, 2, 6, 10, 14, 3, 7, 11, 15]);
        var offset16 = Vector256.Create(16);
        var mid = Vector256.Create(128);
        var k298 = Vector256.Create(298);
        var k409 = Vector256.Create(409);
        var k100 = Vector256.Create(100);
        var k208 = Vector256.Create(208);
        var k516 = Vector256.Create(516);
        var round = Vector256.Create(128);
        var roundChroma = Vector256.Create(2);
        var zero = Vector256<int>.Zero;
        var max = Vector256.Create(255);
        var alpha = Vector128.Create(255);
        var topWeight = Vector256.Create(4 - fy);
        var bottomWeight = Vector256.Create(fy);
        ref var dstRef = ref MemoryMarshal.GetReference(destination);

        var i = 0;
        if (!PreferVector128 && Vector256.IsHardwareAccelerated && Avx2.IsSupported)
        {
            // 宽读按 16 字节取，故要求 i + 16 <= pixelCount。
            for (; i + 16 <= pixelCount; i += 8)
            {
                var c = Vector256.Subtract(Load8ToInt32(y, i), offset16);

                var u = Vector256.ShiftRightArithmetic(
                    Vector256.Add(
                        Vector256.Add(
                            Vector256.Multiply(Load8ToInt32(uTop, i), topWeight),
                            Vector256.Multiply(Load8ToInt32(uBottom, i), bottomWeight)),
                        roundChroma),
                    2);
                var v = Vector256.ShiftRightArithmetic(
                    Vector256.Add(
                        Vector256.Add(
                            Vector256.Multiply(Load8ToInt32(vTop, i), topWeight),
                            Vector256.Multiply(Load8ToInt32(vBottom, i), bottomWeight)),
                        roundChroma),
                    2);

                var d = Vector256.Subtract(u, mid);
                var e = Vector256.Subtract(v, mid);

                var yTerm = Vector256.Multiply(c, k298);
                var r = Vector256.ShiftRightArithmetic(
                    Vector256.Add(Vector256.Add(yTerm, Vector256.Multiply(e, k409)), round), 8);
                var g = Vector256.ShiftRightArithmetic(
                    Vector256.Subtract(
                        Vector256.Subtract(Vector256.Add(yTerm, round), Vector256.Multiply(d, k100)),
                        Vector256.Multiply(e, k208)),
                    8);
                var b = Vector256.ShiftRightArithmetic(
                    Vector256.Add(Vector256.Add(yTerm, Vector256.Multiply(d, k516)), round), 8);

                r = Vector256.Min(Vector256.Max(r, zero), max);
                g = Vector256.Min(Vector256.Max(g, zero), max);
                b = Vector256.Min(Vector256.Max(b, zero), max);

                StoreRgba4(r.GetLower(), g.GetLower(), b.GetLower(), interleave, alpha, ref dstRef, i * 4);
                StoreRgba4(r.GetUpper(), g.GetUpper(), b.GetUpper(), interleave, alpha, ref dstRef, (i + 4) * 4);
            }
        }
        else if (Vector128.IsHardwareAccelerated)
        {
            // ARM64 走这里：Vector128 直接映射 Neon；x64 无 AVX2 时同样走这里。
            i = YuvToRgbaVector128(y, uTop, uBottom, vTop, vBottom, fy, destination, pixelCount);
        }

        for (; i < pixelCount; i++)
        {
            var u = (uTop[i] * (4 - fy) + uBottom[i] * fy + 2) >> 2;
            var v = (vTop[i] * (4 - fy) + vBottom[i] * fy + 2) >> 2;
            var c = y[i] - 16;
            var d = u - 128;
            var e = v - 128;
            var offset = i * 4;
            destination[offset] = ScalarClamp((298 * c + 409 * e + 128) >> 8);
            destination[offset + 1] = ScalarClamp((298 * c - 100 * d - 208 * e + 128) >> 8);
            destination[offset + 2] = ScalarClamp((298 * c + 516 * d + 128) >> 8);
            destination[offset + 3] = 255;
        }
    }

    /// <summary>读 8 字节扩为 8 个 int32；要求 offset + 16 落在源范围内（一次 16 字节载入）。</summary>
    private static Vector256<int> Load8ToInt32(ReadOnlySpan<byte> source, int offset)
    {
        ref var srcRef = ref MemoryMarshal.GetReference(source);
        var bytes = Vector128.LoadUnsafe(ref srcRef, (nuint)offset);
        if (Avx2.IsSupported) return Avx2.ConvertToVector256Int32(bytes);

        return Vector256.Create(
            bytes.GetElement(0), bytes.GetElement(1), bytes.GetElement(2), bytes.GetElement(3),
            bytes.GetElement(4), bytes.GetElement(5), bytes.GetElement(6), bytes.GetElement(7));
    }

    /// <summary>4 个已 clamp 到 0..255 的 int32 lane → 交织的 RGBA 字节组。</summary>
    private static void StoreRgba4(Vector128<int> r, Vector128<int> g, Vector128<int> b, Vector128<byte> interleave, Vector128<int> alpha, ref byte destination, int byteOffset)
    {
        var rg = Vector128.Narrow(r, g);
        var ba = Vector128.Narrow(b, alpha);
        Vector128.StoreUnsafe(
            Vector128.Shuffle(Vector128.Narrow(rg.AsUInt16(), ba.AsUInt16()), interleave),
            ref destination,
            (nuint)byteOffset);
    }

    private static byte ScalarClamp(int value) => (byte)(value < 0 ? 0 : value > 255 ? 255 : value);

    private void Dispose()
    {
        BufferPool.Return(_y);
        BufferPool.Return(_u);
        BufferPool.Return(_v);
    }
}
