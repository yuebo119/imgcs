// TGA RLE 解码沙盒（阶段 2）：整帧「逐像素通用路径」对「按段整段写」。
// 只覆盖 24 位真彩、类型 10、顶行优先、非水平翻转的形态；其余形态生产路径不变。
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using ImgCs.Codecs.Tga;
using ImgCs.Core.Pixels;
using ImgCs.TestKit;

namespace ImgCs.Benchmarks;

internal sealed class TgaRleDecodeCase(string name, byte[] stream, byte[] destination, int width, int height, bool batched) : IKernelCase
{
    public string KernelName { get; } = name;

    public void Run()
    {
        var ok = batched
            ? TgaRleKernel.DecodeRowBatch(stream, destination, width, height)
            : TgaRleKernel.DecodeScalar(stream, destination, width, height);
        if (!ok) throw new InvalidOperationException("decode failed");
    }
}

internal static class TgaRleKernel
{
    public const int Width = 1920;
    public const int Height = 1080;

    public static byte[] BuildStream(TestCorpusProfile profile, ulong seed = 0xBEEF, int width = Width, int height = Height)
    {
        var rgba = TestCorpus.Build(profile, width, height, seed);
        var bound = TgaCodec.GetMaxEncodedSize(width, height);
        var stream = new byte[bound];
        if (!TgaCodec.TryEncode(rgba, width, height, width * 4, new TgaEncodeOptions { UseRle = true }, stream, out var written, out var error))
        {
            throw new InvalidOperationException($"TGA RLE 编码失败：{error}");
        }

        return stream.AsSpan(0, written).ToArray();
    }

    /// <summary>与矩阵同源：参考实现的公开编码器产 24 位 RLE 流。</summary>
    public static byte[] BuildReferenceStream(TestCorpusProfile profile, ulong seed = 0xBEEF, int width = Width, int height = Height)
    {
        var rgba = TestCorpus.Build(profile, width, height, seed);
        using var image = SixLabors.ImageSharp.Image.LoadPixelData<SixLabors.ImageSharp.PixelFormats.Rgba32>(rgba, width, height);
        using var stream = new MemoryStream();
        image.Save(stream, ReferenceEncoders.Tga(rle: true));
        return stream.ToArray();
    }

    public static string Header(ReadOnlySpan<byte> data) =>
        $"type={data[2]} bpp={data[16]} descriptor=0x{data[17]:X2}";

    /// <summary>解析 packet 形态：重复段与字面量段的个数、像素数、跨行段数。</summary>
    public static string Describe(ReadOnlySpan<byte> data, int width, int height)
    {
        var position = 18;
        var pixelBytes = data[16] == 32 ? 4 : 3;
        var total = width * height;
        var pixel = 0;
        var runs = 0;
        var runPixels = 0;
        var raws = 0;
        var rawPixels = 0;
        var crossRow = 0;
        while (pixel < total)
        {
            var packet = data[position++];
            var length = (packet & 0x7F) + 1;
            var remaining = Math.Min(length, total - pixel);
            if (remaining < length) crossRow++; // 末尾截断不算跨行，此处仅统计不完整段
            if ((packet & 0x80) != 0)
            {
                runs++;
                runPixels += remaining;
                position += pixelBytes;
                if ((pixel % width) + remaining > width) crossRow++;
            }
            else
            {
                raws++;
                rawPixels += remaining;
                position += remaining * pixelBytes;
                if ((pixel % width) + remaining > width) crossRow++;
            }

            pixel += remaining;
        }

        return $"重复段 {runs}（{runPixels} px，均值 {(runs == 0 ? 0 : (double)runPixels / runs):F1}），" +
               $"字面量段 {raws}（{rawPixels} px，均值 {(raws == 0 ? 0 : (double)rawPixels / raws):F1}），" +
               $"跨行段 {crossRow}，流 {data.Length} B";
    }

    /// <summary>现状路径：逐像素 switch + WritePixelAt 等价写法。</summary>
    public static bool DecodeScalar(ReadOnlySpan<byte> data, Span<byte> destination, int width, int height)
    {
        var stride = width * 4;
        var position = 18;
        var pixelBytes = data[16] == 32 ? 4 : 3;
        var total = (long)width * height;
        var pixel = 0L;
        var row = 0;
        var col = 0;
        while (pixel < total)
        {
            var packet = data[position++];
            var length = (packet & 0x7F) + 1;
            if ((packet & 0x80) != 0)
            {
                if (position + pixelBytes > data.Length) return false;
                var b = data[position];
                var g = data[position + 1];
                var r = data[position + 2];
                var a = pixelBytes == 4 ? data[position + 3] : (byte)255;
                position += pixelBytes;
                for (var i = 0; i < length && pixel < total; i++, pixel++)
                {
                    WritePixelAt(destination, stride, row, col, r, g, b, a);
                    if (++col == width) { col = 0; row++; }
                }
            }
            else
            {
                for (var i = 0; i < length && pixel < total; i++, pixel++)
                {
                    if (position + pixelBytes > data.Length) return false;
                    var b = data[position];
                    var g = data[position + 1];
                    var r = data[position + 2];
                    var a = pixelBytes == 4 ? data[position + 3] : (byte)255;
                    position += pixelBytes;
                    WritePixelAt(destination, stride, row, col, r, g, b, a);
                    if (++col == width) { col = 0; row++; }
                }
            }
        }

        return true;
    }

    /// <summary>候选路径：段按行拆开后整段写。重复段用 Span&lt;uint&gt;.Fill，字面量段用 PixelOps 的 SIMD 转换。</summary>
    public static bool DecodeRowBatch(ReadOnlySpan<byte> data, Span<byte> destination, int width, int height)
    {
        var stride = width * 4;
        var position = 18;
        var pixelBytes = data[16] == 32 ? 4 : 3;
        var total = width * height;
        var pixel = 0;
        var row = 0;
        var col = 0;
        while (pixel < total)
        {
            var packet = data[position++];
            var length = (packet & 0x7F) + 1;
            var remaining = length;
            if ((packet & 0x80) != 0)
            {
                if (position + pixelBytes > data.Length) return false;
                var b = data[position];
                var g = data[position + 1];
                var r = data[position + 2];
                var a = pixelBytes == 4 ? data[position + 3] : (byte)255;
                position += pixelBytes;
                var pattern = (uint)(r | g << 8 | b << 16 | a << 24);
                while (remaining > 0 && pixel < total)
                {
                    var count = Math.Min(Math.Min(remaining, width - col), total - pixel);
                    var target = destination.Slice(row * stride + col * 4, count * 4);
                    MemoryMarshal.Cast<byte, uint>(target).Fill(pattern);
                    pixel += count;
                    remaining -= count;
                    col += count;
                    if (col == width) { col = 0; row++; }
                }
            }
            else
            {
                var bytes = remaining * pixelBytes;
                if (position + bytes > data.Length) return false;
                var source = data.Slice(position, bytes);
                position += bytes;
                var sourceOffset = 0;
                while (remaining > 0 && pixel < total)
                {
                    var count = Math.Min(Math.Min(remaining, width - col), total - pixel);
                    var target = destination.Slice(row * stride + col * 4, count * 4);
                    if (pixelBytes == 3)
                    {
                        PixelOps.Rgb24ToRgba(source.Slice(sourceOffset, count * 3), count * 3, target, count * 4, count, 1, swapRedBlue: true);
                    }
                    else
                    {
                        // 源 BGRA 到目标 RGBA 的首末通道交换与 RGBA→BGRA 是同一操作
                        PixelOps.RgbaToBgra(source.Slice(sourceOffset, count * 4), count * 4, target, count * 4, count, 1);
                    }

                    sourceOffset += count * pixelBytes;
                    pixel += count;
                    remaining -= count;
                    col += count;
                    if (col == width) { col = 0; row++; }
                }
            }
        }

        return true;
    }


    /// <summary>候选路径之二：字面量段用 Vector256 一次 8 像素（24 字节源 → 32 字节目标，跨 lane shuffle）。</summary>
    public static bool DecodeRowBatch256(ReadOnlySpan<byte> data, Span<byte> destination, int width, int height)
    {
        var stride = width * 4;
        var position = 18;
        var pixelBytes = data[16] == 32 ? 4 : 3;
        var total = width * height;
        var pixel = 0;
        var row = 0;
        var col = 0;
        var crossLane = Vector256.Create<byte>(
            [2, 1, 0, 0, 5, 4, 3, 0, 8, 7, 6, 0, 11, 10, 9, 0,
             14, 13, 12, 0, 17, 16, 15, 0, 20, 19, 18, 0, 23, 22, 21, 0]);
        var alphaOr = Vector256.Create(0xFF000000u).AsByte();
        while (pixel < total)
        {
            var packet = data[position++];
            var length = (packet & 0x7F) + 1;
            var remaining = length;
            if ((packet & 0x80) != 0)
            {
                if (position + pixelBytes > data.Length) return false;
                var alpha = pixelBytes == 4 ? data[position + 3] : (byte)255;
                var pattern = (uint)(data[position + 2] | data[position + 1] << 8 | data[position] << 16 | alpha << 24);
                position += pixelBytes;
                while (remaining > 0 && pixel < total)
                {
                    var count = Math.Min(Math.Min(remaining, width - col), total - pixel);
                    var target = destination.Slice(row * stride + col * 4, count * 4);
                    MemoryMarshal.Cast<byte, uint>(target).Fill(pattern);
                    pixel += count;
                    remaining -= count;
                    col += count;
                    if (col == width) { col = 0; row++; }
                }
            }
            else
            {
                var bytes = Math.Min(remaining, total - pixel) * pixelBytes;
                if (position + bytes > data.Length) return false;
                var source = data.Slice(position, bytes);
                position += bytes;
                var sourceOffset = 0;
                while (remaining > 0 && pixel < total)
                {
                    var count = Math.Min(Math.Min(remaining, width - col), total - pixel);
                    var target = destination.Slice(row * stride + col * 4, count * 4);
                    if (pixelBytes == 3)
                    {
                        var x = 0;
                        for (; x + 11 <= count; x += 8)
                        {
                            var raw = Vector256.LoadUnsafe(ref MemoryMarshal.GetReference(source), (nuint)(sourceOffset + x * 3));
                            var shuffled = Vector256.Shuffle(raw, crossLane) | alphaOr;
                            Vector256.StoreUnsafe(shuffled, ref MemoryMarshal.GetReference(target), (nuint)(x * 4));
                        }

                        for (; x < count; x++)
                        {
                            var o = x * 4;
                            var i = sourceOffset + x * 3;
                            target[o] = source[i + 2];
                            target[o + 1] = source[i + 1];
                            target[o + 2] = source[i];
                            target[o + 3] = 255;
                        }
                    }
                    else
                    {
                        PixelOps.RgbaToBgra(source.Slice(sourceOffset, count * 4), count * 4, target, count * 4, count, 1);
                    }

                    sourceOffset += count * pixelBytes;
                    pixel += count;
                    remaining -= count;
                    col += count;
                    if (col == width) { col = 0; row++; }
                }
            }
        }

        return true;
    }


    /// <summary>候选路径之三：在 rowbatch 基础上，短段（&lt;4 像素）跳过 Fill/PixelOps 的固定开销，直接内联写。</summary>
    public static bool DecodeRowBatchShort(ReadOnlySpan<byte> data, Span<byte> destination, int width, int height)
    {
        var stride = width * 4;
        var position = 18;
        var pixelBytes = data[16] == 32 ? 4 : 3;
        var total = width * height;
        var pixel = 0;
        var row = 0;
        var col = 0;
        while (pixel < total)
        {
            var packet = data[position++];
            var remaining = (packet & 0x7F) + 1;
            if ((packet & 0x80) != 0)
            {
                if (position + pixelBytes > data.Length) return false;
                var alpha = pixelBytes == 4 ? data[position + 3] : (byte)255;
                var pattern = (uint)(data[position + 2] | data[position + 1] << 8 | data[position] << 16 | alpha << 24);
                position += pixelBytes;
                while (remaining > 0 && pixel < total)
                {
                    var count = Math.Min(Math.Min(remaining, width - col), total - pixel);
                    var target = destination.Slice(row * stride + col * 4, count * 4);
                    if (count <= 4)
                    {
                        var units = MemoryMarshal.Cast<byte, uint>(target);
                        for (var i = 0; i < count; i++) units[i] = pattern;
                    }
                    else
                    {
                        MemoryMarshal.Cast<byte, uint>(target).Fill(pattern);
                    }

                    pixel += count;
                    remaining -= count;
                    col += count;
                    if (col == width) { col = 0; row++; }
                }
            }
            else
            {
                var bytes = Math.Min(remaining, total - pixel) * pixelBytes;
                if (position + bytes > data.Length) return false;
                var source = data.Slice(position, bytes);
                position += bytes;
                var sourceOffset = 0;
                while (remaining > 0 && pixel < total)
                {
                    var count = Math.Min(Math.Min(remaining, width - col), total - pixel);
                    var target = destination.Slice(row * stride + col * 4, count * 4);
                    if (count <= 4 && pixelBytes == 3)
                    {
                        for (var i = 0; i < count; i++)
                        {
                            var si = sourceOffset + i * 3;
                            var di = i * 4;
                            target[di] = source[si + 2];
                            target[di + 1] = source[si + 1];
                            target[di + 2] = source[si];
                            target[di + 3] = 255;
                        }
                    }
                    else if (count <= 4)
                    {
                        for (var i = 0; i < count; i++)
                        {
                            var si = sourceOffset + i * 4;
                            var di = i * 4;
                            target[di] = source[si + 2];
                            target[di + 1] = source[si + 1];
                            target[di + 2] = source[si];
                            target[di + 3] = source[si + 3];
                        }
                    }
                    else if (pixelBytes == 3)
                    {
                        PixelOps.Rgb24ToRgba(source.Slice(sourceOffset, count * 3), count * 3, target, count * 4, count, 1, swapRedBlue: true);
                    }
                    else
                    {
                        PixelOps.RgbaToBgra(source.Slice(sourceOffset, count * 4), count * 4, target, count * 4, count, 1);
                    }

                    sourceOffset += count * pixelBytes;
                    pixel += count;
                    remaining -= count;
                    col += count;
                    if (col == width) { col = 0; row++; }
                }
            }
        }

        return true;
    }


    /// <summary>候选路径之四：重复段在行内一次 16 字节 store 覆盖 4 像素（越界部分由后续段回填）。</summary>
    public static bool DecodeRowBatchStore4(ReadOnlySpan<byte> data, Span<byte> destination, int width, int height)
    {
        var stride = width * 4;
        var position = 18;
        var pixelBytes = data[16] == 32 ? 4 : 3;
        var total = width * height;
        var pixel = 0;
        var row = 0;
        var col = 0;
        while (pixel < total)
        {
            var packet = data[position++];
            var remaining = (packet & 0x7F) + 1;
            if ((packet & 0x80) != 0)
            {
                if (position + pixelBytes > data.Length) return false;
                var alpha = pixelBytes == 4 ? data[position + 3] : (byte)255;
                var pattern = (uint)(data[position + 2] | data[position + 1] << 8 | data[position] << 16 | alpha << 24);
                position += pixelBytes;
                while (remaining > 0 && pixel < total)
                {
                    var count = Math.Min(Math.Min(remaining, width - col), total - pixel);
                    var offset = row * stride + col * 4;
                    if (count <= 4 && col + 4 <= width && pixel + 4 <= total)
                    {
                        // 写满 4 像素；count 之外的 4-count 个像素属于后续段，会被覆盖
                        var quad = Vector128.Create(pattern).AsByte();
                        quad.StoreUnsafe(ref MemoryMarshal.GetReference(destination), (nuint)offset);
                    }
                    else
                    {
                        var target = destination.Slice(offset, count * 4);
                        MemoryMarshal.Cast<byte, uint>(target).Fill(pattern);
                    }

                    pixel += count;
                    remaining -= count;
                    col += count;
                    if (col == width) { col = 0; row++; }
                }
            }
            else
            {
                var bytes = Math.Min(remaining, total - pixel) * pixelBytes;
                if (position + bytes > data.Length) return false;
                var source = data.Slice(position, bytes);
                position += bytes;
                var sourceOffset = 0;
                while (remaining > 0 && pixel < total)
                {
                    var count = Math.Min(Math.Min(remaining, width - col), total - pixel);
                    var target = destination.Slice(row * stride + col * 4, count * 4);
                    if (pixelBytes == 3)
                    {
                        PixelOps.Rgb24ToRgba(source.Slice(sourceOffset, count * 3), count * 3, target, count * 4, count, 1, swapRedBlue: true);
                    }
                    else
                    {
                        PixelOps.RgbaToBgra(source.Slice(sourceOffset, count * 4), count * 4, target, count * 4, count, 1);
                    }

                    sourceOffset += count * pixelBytes;
                    pixel += count;
                    remaining -= count;
                    col += count;
                    if (col == width) { col = 0; row++; }
                }
            }
        }

        return true;
    }


    /// <summary>候选合成：重复段用 4 像素整块 store，字面量段用 Vector256（不足 11 像素走内联尾）。</summary>
    public static bool DecodeCombined(ReadOnlySpan<byte> data, Span<byte> destination, int width, int height)
    {
        var stride = width * 4;
        var position = 18;
        var pixelBytes = data[16] == 32 ? 4 : 3;
        var total = width * height;
        var pixel = 0;
        var row = 0;
        var col = 0;
        var crossLane = Vector256.Create<byte>(
            [2, 1, 0, 0, 5, 4, 3, 0, 8, 7, 6, 0, 11, 10, 9, 0,
             14, 13, 12, 0, 17, 16, 15, 0, 20, 19, 18, 0, 23, 22, 21, 0]);
        var alphaOr = Vector256.Create(0xFF000000u).AsByte();
        while (pixel < total)
        {
            var packet = data[position++];
            var remaining = (packet & 0x7F) + 1;
            if ((packet & 0x80) != 0)
            {
                if (position + pixelBytes > data.Length) return false;
                var alpha = pixelBytes == 4 ? data[position + 3] : (byte)255;
                var pattern = (uint)(data[position + 2] | data[position + 1] << 8 | data[position] << 16 | alpha << 24);
                position += pixelBytes;
                while (remaining > 0 && pixel < total)
                {
                    var count = Math.Min(Math.Min(remaining, width - col), total - pixel);
                    var offset = row * stride + col * 4;
                    if (count <= 4 && col + 4 <= width && pixel + 4 <= total)
                    {
                        var quad = Vector128.Create(pattern).AsByte();
                        quad.StoreUnsafe(ref MemoryMarshal.GetReference(destination), (nuint)offset);
                    }
                    else
                    {
                        MemoryMarshal.Cast<byte, uint>(destination.Slice(offset, count * 4)).Fill(pattern);
                    }

                    pixel += count;
                    remaining -= count;
                    col += count;
                    if (col == width) { col = 0; row++; }
                }
            }
            else
            {
                var bytes = Math.Min(remaining, total - pixel) * pixelBytes;
                if (position + bytes > data.Length) return false;
                var source = data.Slice(position, bytes);
                position += bytes;
                var sourceOffset = 0;
                while (remaining > 0 && pixel < total)
                {
                    var count = Math.Min(Math.Min(remaining, width - col), total - pixel);
                    var target = destination.Slice(row * stride + col * 4, count * 4);
                    if (pixelBytes == 3)
                    {
                        var x = 0;
                        for (; x + 11 <= count; x += 8)
                        {
                            var raw = Vector256.LoadUnsafe(ref MemoryMarshal.GetReference(source), (nuint)(sourceOffset + x * 3));
                            var shuffled = Vector256.Shuffle(raw, crossLane) | alphaOr;
                            Vector256.StoreUnsafe(shuffled, ref MemoryMarshal.GetReference(target), (nuint)(x * 4));
                        }

                        for (; x < count; x++)
                        {
                            var o = x * 4;
                            var i = sourceOffset + x * 3;
                            target[o] = source[i + 2];
                            target[o + 1] = source[i + 1];
                            target[o + 2] = source[i];
                            target[o + 3] = 255;
                        }
                    }
                    else
                    {
                        PixelOps.RgbaToBgra(source.Slice(sourceOffset, count * 4), count * 4, target, count * 4, count, 1);
                    }

                    sourceOffset += count * pixelBytes;
                    pixel += count;
                    remaining -= count;
                    col += count;
                    if (col == width) { col = 0; row++; }
                }
            }
        }

        return true;
    }

    private static void WritePixelAt(Span<byte> destination, int stride, int row, int col, byte r, byte g, byte b, byte a)
    {
        var offset = (row * stride) + (col * 4);
        destination[offset] = r;
        destination[offset + 1] = g;
        destination[offset + 2] = b;
        destination[offset + 3] = a;
    }
}