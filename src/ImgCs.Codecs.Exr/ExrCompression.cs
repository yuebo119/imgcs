using System.IO.Compression;

namespace ImgCs.Codecs.Exr;

/// <summary>
/// EXR 块压缩：NONE 以外的 RLE、ZIPS、ZIP。ZIP 在 zlib 前做 even/odd 重排与差分预测，
/// 与公开格式说明一致；顺序反了虽能自洽往返，但独立解码器无法读取。
/// </summary>
internal static class ExrBlockCodec
{
    public static bool TryDecompressRle(ReadOnlySpan<byte> input, Span<byte> output)
    {
        var i = 0;
        var o = 0;
        while (i < input.Length && o < output.Length)
        {
            var control = (sbyte)input[i++];
            if (control >= 0)
            {
                var count = control + 1;
                if (i >= input.Length || o + count > output.Length)
                {
                    return false;
                }

                output.Slice(o, count).Fill(input[i++]);
                o += count;
            }
            else
            {
                var count = -control;
                if (i + count > input.Length || o + count > output.Length)
                {
                    return false;
                }

                input.Slice(i, count).CopyTo(output[o..]);
                i += count;
                o += count;
            }
        }

        return i == input.Length && o == output.Length;
    }

    public static int EncodeRle(ReadOnlySpan<byte> input, Span<byte> output)
    {
        var i = 0;
        var o = 0;
        while (i < input.Length)
        {
            var run = 1;
            while (i + run < input.Length && input[i + run] == input[i] && run < 128)
            {
                run++;
            }

            if (run >= 2)
            {
                if (o + 2 > output.Length)
                {
                    return -1;
                }

                output[o++] = (byte)(run - 1);
                output[o++] = input[i];
                i += run;
                continue;
            }

            var start = i;
            var literal = 0;
            while (i < input.Length && literal < 128)
            {
                if (i + 1 < input.Length && input[i] == input[i + 1])
                {
                    break;
                }

                i++;
                literal++;
            }

            if (literal == 0)
            {
                literal = 1;
                i = start + 1;
            }

            if (o + 1 + literal > output.Length)
            {
                return -1;
            }

            output[o++] = (byte)(-literal);
            input.Slice(start, literal).CopyTo(output[o..]);
            o += literal;
        }

        return o;
    }

    public static void ZipTransform(ReadOnlySpan<byte> input, Span<byte> output)
    {
        var n = input.Length;
        var firstHalf = (n + 1) / 2;
        for (var i = 0; i < firstHalf; i++)
        {
            output[i] = input[i * 2];
        }

        for (var i = 0; i < n - firstHalf; i++)
        {
            output[firstHalf + i] = input[i * 2 + 1];
        }

        for (var i = n - 1; i >= 1; i--)
        {
            output[i] = (byte)(output[i] - output[i - 1] + 128);
        }
    }

    /// <summary>T-R02：ZIP 反变换（反差分 + 去重排），结果留在 <paramref name="temporary"/>，
    /// 不回拷 <paramref name="data"/>，由调用方直接消费（省每块一遍 raw 写）。</summary>
    public static bool TryZipInverse(Span<byte> data, Span<byte> temporary)
    {
        if (temporary.Length < data.Length)
        {
            return false;
        }

        for (var i = 1; i < data.Length; i++)
        {
            data[i] = (byte)(data[i] + data[i - 1] - 128);
        }

        var n = data.Length;
        var firstHalf = (n + 1) / 2;
        for (var i = 0; i < firstHalf; i++)
        {
            temporary[i * 2] = data[i];
        }

        for (var i = 0; i < n - firstHalf; i++)
        {
            temporary[i * 2 + 1] = data[firstHalf + i];
        }

        return true;
    }

    public static bool TryInflate(ReadOnlySpan<byte> input, Span<byte> output)
    {
        try
        {
            using var source = new MemoryStream(input.ToArray(), writable: false);
            using var zlib = new ZLibStream(source, CompressionMode.Decompress);
            zlib.ReadExactly(output);
            return true;
        }
        catch (InvalidDataException)
        {
            return false;
        }
        catch (EndOfStreamException)
        {
            return false;
        }
    }

    public static int Deflate(ReadOnlySpan<byte> input, byte[] output)
    {
        try
        {
            using var target = new MemoryStream(output, writable: true);
            using (var zlib = new ZLibStream(target, CompressionLevel.Optimal, leaveOpen: true))
            {
                zlib.Write(input);
            }

            return (int)target.Position;
        }
        catch (NotSupportedException)
        {
            return -1;
        }
    }
}
