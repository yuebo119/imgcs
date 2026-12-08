// GIF 编码主流程：透明扫描、量化、调色板写出、LZW 与子块打包。
using ImgCs.Core;
using ImgCs.Primitives.Memory;

namespace ImgCs.Codecs.Gif;

internal static partial class GifCodec
{
    private static bool EncodeCore(in EncodeRequest<GifEncodeOptions> request, out int bytesWritten, out EncodeError error)
    {
        bytesWritten = 0;
        error = EncodeError.None;
        var rgba = request.Source.Pixels;
        var width = request.Source.Width;
        var height = request.Source.Height;
        var sourceStride = request.Source.Stride;
        var options = request.Options;
        var destination = request.Destination;

        var trace = PhaseTrace;
        var encodeStart = trace ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;

        var hasTransparency = false;
        for (var y = 0; y < height && !hasTransparency; y++)
        {
            var row = y * sourceStride;
            for (var x = 0; x < width; x++)
            {
                if (rgba[row + x * 4 + 3] < 128)
                {
                    hasTransparency = options.Transparency;
                    break;
                }
            }
        }

        var afterAlphaScan = trace ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;

        var maxColors = Math.Clamp(options.PaletteColors, 2, 256);
        var paletteSize = Math.Min(maxColors, hasTransparency ? 255 : 256);
        var allocStart = AllocNow();
        // indices 与输出缓冲都走池租借（ADR-003）。池返回的数组可能大于请求，indices 的有效长度是像素数
        var pixelCount = width * height;
        var indices = BufferPool.Rent(pixelCount, out var indicesView);
        var bound = GetMaxEncodedSize(width, height);
        var rented = BufferPool.Rent(bound);
        try
        {
            AllocMark("indices", ref allocStart);
            var palette = Quantizer.Build(rgba, width, height, sourceStride, paletteSize, hasTransparency, indicesView, out var usedColors, options.Dither);
            AllocMark("quantize", ref allocStart);

            var afterQuantize = trace ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;

            var logicalPaletteSize = 2;
            while (logicalPaletteSize < Math.Max(2, usedColors + (hasTransparency ? 1 : 0))) logicalPaletteSize <<= 1;
            logicalPaletteSize = Math.Min(256, logicalPaletteSize);

            var position = 0;
            WriteAscii(rented, ref position, "GIF89a");
            rented[position++] = (byte)width;
            rented[position++] = (byte)(width >> 8);
            rented[position++] = (byte)height;
            rented[position++] = (byte)(height >> 8);
            rented[position++] = (byte)(0x80 | (BitsForSize(logicalPaletteSize) - 1)); // 全局颜色表
            rented[position++] = 0;
            rented[position++] = 0;

            for (var i = 0; i < logicalPaletteSize; i++)
            {
                var (r, g, b) = i < usedColors ? palette[i] : ((byte)0, (byte)0, (byte)0);
                rented[position++] = r;
                rented[position++] = g;
                rented[position++] = b;
            }

            if (hasTransparency)
            {
                rented[position++] = 0x21;
                rented[position++] = 0xF9;
                rented[position++] = 4;
                rented[position++] = 0x01; // 透明索引有效
                rented[position++] = 0;
                rented[position++] = 0;
                rented[position++] = (byte)usedColors; // 透明索引放在调色板末尾之后
                rented[position++] = 0;
            }

            rented[position++] = 0x2C;
            rented[position++] = 0;
            rented[position++] = 0;
            rented[position++] = 0;
            rented[position++] = 0;
            rented[position++] = (byte)width;
            rented[position++] = (byte)(width >> 8);
            rented[position++] = (byte)height;
            rented[position++] = (byte)(height >> 8);
            rented[position++] = 0; // 无局部颜色表、无交错

            var lzw = LzwEncoder.Encode(indicesView, 8, out var lzwLength);
            AllocMark("lzw", ref allocStart);
            var afterLzw = trace ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            try
            {
                rented[position++] = 8; // 最小码长
                position += WriteSubBlocks(rented.AsSpan(position), lzw.AsSpan(0, lzwLength));
            }
            finally
            {
                BufferPool.Return(lzw);
            }
            rented[position++] = 0x3B;

            if (!EncodeDestinationGuard.Ensure(destination, position, out bytesWritten, out error)) return false;

            rented.AsSpan(0, position).CopyTo(destination);
            bytesWritten = position;

            if (trace)
            {
                var ticksToMs = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                _alphaTicks = afterAlphaScan - encodeStart;
                _quantizeTicks = afterQuantize - afterAlphaScan;
                _lzwTicks = afterLzw - afterQuantize;
                EncodePhaseMs = (
                    _alphaTicks * ticksToMs,
                    _quantizeTicks * ticksToMs,
                    _lzwTicks * ticksToMs,
                    (System.Diagnostics.Stopwatch.GetTimestamp() - encodeStart) * ticksToMs);
            }

            return true;
        }
        finally
        {
            BufferPool.Return(rented);
            BufferPool.Return(indices);
        }
    }

    private static int BitsForSize(int size)
    {
        var bits = 1;
        while ((1 << bits) < size) bits++;
        return bits;
    }

    private static void WriteAscii(byte[] destination, ref int position, string text)
    {
        for (var i = 0; i < text.Length; i++) destination[position++] = (byte)text[i];
    }

    private static int WriteSubBlocks(Span<byte> destination, ReadOnlySpan<byte> data)
    {
        var position = 0;
        var offset = 0;
        while (offset < data.Length)
        {
            var count = Math.Min(255, data.Length - offset);
            destination[position++] = (byte)count;
            data.Slice(offset, count).CopyTo(destination.Slice(position));
            position += count;
            offset += count;
        }

        destination[position++] = 0;
        return position;
    }
}
