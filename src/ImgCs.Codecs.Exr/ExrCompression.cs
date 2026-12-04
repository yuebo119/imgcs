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

    /// <summary>T-R02：ZIP 反差分（就地）。去重排不再生成整帧 temporary，由散射期按
    /// <c>k 偶数→k/2、k 奇数→firstHalf+k/2</c> 的映射直接读取 raw。</summary>
    public static void UnzipDifferenceInPlace(Span<byte> data)
    {
        for (var i = 1; i < data.Length; i++)
        {
            data[i] = (byte)(data[i] + data[i - 1] - 128);
        }
    }

    /// <summary>
    /// T-F05：跨度入口直接消费源切片，省每块一次 <c>input.ToArray()</c> 与 Stream 层。
    /// 判据与旧 <c>ReadExactly</c> 形态一致：解出量不足 output 长度判失败，多出的数据忽略。
    /// 与 PNG/TIFF 解码的零拷贝 inflate 同一形态。
    /// </summary>
    public static bool TryInflate(ReadOnlySpan<byte> input, Span<byte> output)
    {
        var expected = output.Length;
        using var decoder = new System.IO.Compression.ZLibDecoder();
        var total = 0;
        var remaining = output;
        while (!input.IsEmpty)
        {
            var status = decoder.Decompress(input, remaining, out var consumed, out var written);
            input = input[consumed..];
            remaining = remaining[written..];
            total += written;

            if (status == System.Buffers.OperationStatus.Done) break;
            if (status == System.Buffers.OperationStatus.InvalidData) return false;
            if (status == System.Buffers.OperationStatus.DestinationTooSmall) break;
        }

        return total >= expected;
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
