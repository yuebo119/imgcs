// QOI 编解码（qoi 规范：14 字节头 + 操作码流 + 8 字节结束标记）。
using ImgCs.Core;
using ImgCs.Primitives.Memory;

namespace ImgCs.Codecs.Qoi;

internal static class QoiCodec
{
    public static bool TryDecode(in DecodeRequest request, out DecodeResult result)
    {
        var data = request.Input;
        if (!TryParseHeader(data, out var width, out var height, out var channels, out var error))
        {
            result = DecodeResult.Failure(error);
            return false;
        }

        var info = new ImageInfo(ImageFormat.Qoi, width, height, 8, hasAlpha: channels == 4, isInterlaced: false);
        if (!request.TryPrepare(info, out var prepared, out var allocatedRgba, out error))
        {
            result = DecodeResult.Failure(error);
            return false;
        }

        if (request.Mode == DecodeMode.InfoOnly)
        {
            result = new DecodeResult(info, DecodeError.None, allocatedRgba);
            return true;
        }

        var destination = prepared.Pixels;
        var stride = prepared.Stride;

        var index = new (byte R, byte G, byte B, byte A)[64];
        byte r = 0, g = 0, b = 0, a = 255;
        var offset = 14;
        var pixel = 0L;
        var total = (long)width * height;
        // 输出偏移与行内剩余像素全程递推：省掉旧实现每像素两次 64 位除法（pixel / width、pixel % width）
        var outputOffset = 0;
        var rowRemaining = width;

        while (pixel < total)
        {
            if (offset >= data.Length) { error = DecodeError.Truncated; result = DecodeResult.Failure(error); return false; }
            var op = data[offset++];

            if (op == 0xFE) // QOI_OP_RGB
            {
                if (offset + 3 > data.Length) { error = DecodeError.Truncated; result = DecodeResult.Failure(error); return false; }
                r = data[offset];
                g = data[offset + 1];
                b = data[offset + 2];
                offset += 3;
                index[Hash(r, g, b, a)] = (r, g, b, a);
                WritePixel(destination, stride, width, r, g, b, a, ref outputOffset, ref rowRemaining);
                pixel++;
            }
            else if (op == 0xFF) // QOI_OP_RGBA
            {
                if (offset + 4 > data.Length) { error = DecodeError.Truncated; result = DecodeResult.Failure(error); return false; }
                r = data[offset];
                g = data[offset + 1];
                b = data[offset + 2];
                a = data[offset + 3];
                offset += 4;
                index[Hash(r, g, b, a)] = (r, g, b, a);
                WritePixel(destination, stride, width, r, g, b, a, ref outputOffset, ref rowRemaining);
                pixel++;
            }
            else
            {
                switch (op & 0xC0)
                {
                    case 0x00: // QOI_OP_INDEX
                        (r, g, b, a) = index[op & 0x3F];
                        WritePixel(destination, stride, width, r, g, b, a, ref outputOffset, ref rowRemaining);
                        pixel++;
                        break;

                    case 0x40: // QOI_OP_DIFF
                        r = (byte)(r + ((op >> 4) & 0x03) - 2);
                        g = (byte)(g + ((op >> 2) & 0x03) - 2);
                        b = (byte)(b + (op & 0x03) - 2);
                        index[Hash(r, g, b, a)] = (r, g, b, a);
                        WritePixel(destination, stride, width, r, g, b, a, ref outputOffset, ref rowRemaining);
                        pixel++;
                        break;

                    case 0x80: // QOI_OP_LUMA
                        if (offset >= data.Length) { error = DecodeError.Truncated; result = DecodeResult.Failure(error); return false; }
                        var b2 = data[offset++];
                        var dg = (op & 0x3F) - 32;
                        r = (byte)(r + dg + ((b2 >> 4) & 0x0F) - 8);
                        g = (byte)(g + dg);
                        b = (byte)(b + dg + (b2 & 0x0F) - 8);
                        index[Hash(r, g, b, a)] = (r, g, b, a);
                        WritePixel(destination, stride, width, r, g, b, a, ref outputOffset, ref rowRemaining);
                        pixel++;
                        break;

                    default: // QOI_OP_RUN
                    {
                        var run = (op & 0x3F) + 1;
                        if (pixel + run > total) run = (int)(total - pixel);
                        WriteRunBatch(destination, stride, width, r, g, b, a, ref outputOffset, ref rowRemaining, run);

                        pixel += run;
                        break;
                    }
                }
            }
        }

        // qoi 规范要求像素流之后有 8 字节结束标记：7 个 0 + 1 个 1。
        // 缺标记按截断；标记内容不符或标记后仍有字节按内容非法（尾随垃圾不是合法 qoi 流）。
        if (data.Length - offset < 8)
        {
            error = DecodeError.Truncated;
            result = DecodeResult.Failure(error);
            return false;
        }

        for (var i = 0; i < 7; i++)
        {
            if (data[offset + i] != 0)
            {
                error = DecodeError.InvalidData;
                result = DecodeResult.Failure(error);
                return false;
            }
        }

        if (data[offset + 7] != 1 || data.Length - offset != 8)
        {
            error = DecodeError.InvalidData;
            result = DecodeResult.Failure(error);
            return false;
        }

        result = new DecodeResult(info, error, allocatedRgba);
        return error == DecodeError.None;
    }

    public static int GetMaxEncodedSize(int width, int height) => 14 + width * height * 5 + 8;

    public static bool TryEncode(in EncodeRequest<EmptyEncodeConfig> request, out EncodeResult result)
    {
        if (!request.TryPrepare(out var error))
        {
            result = EncodeResult.Failure(error);
            return false;
        }

        var encoded = EncodeCore(in request, out var bytesWritten, out error);
        result = new EncodeResult(bytesWritten, error);
        return encoded;
    }

    private static bool EncodeCore(in EncodeRequest<EmptyEncodeConfig> request, out int bytesWritten, out EncodeError error)
    {
        bytesWritten = 0;
        error = EncodeError.None;
        var rgba = request.Source.Pixels;
        var width = request.Source.Width;
        var height = request.Source.Height;
        var sourceStride = request.Source.Stride;
        var destination = request.Destination;
        var bound = GetMaxEncodedSize(width, height);
        // 通道判定走 Vector256 整图 alpha 检查（32 字节一批）；原为逐像素标量循环（1920×1080 为 207 万次迭代）。
        // 三档口径：内核（--kernel alpha-scan）标量 0.974 / Vector128 0.267 / Vector256 0.131 ms；
        // 编码端到端 CaseRunner 口径 2.818 → 2.213 ms（1.273×，产物逐字节一致）；
        // 矩阵端到端两版本同为约 3.9 ms（外层开销与批次噪声掩盖了 0.6 ms 的差）。
        var channels = ImgCs.Core.Pixels.PixelOps.IsOpaque(rgba, sourceStride, width, height) ? 3 : 4;

        // 调用方缓冲达到上界时直写目标，省掉整产物一次拷贝（PhotoLike 判定语料写出边际占 41%，--kernel qoi-write-ab）。
        // 上界不足时退回池租借（PooledBuffer 在作用域结束时归还），末尾按原语义回填所需大小并报 BufferTooSmall。
        var direct = destination.Length >= bound;
        using var rented = direct ? default : new PooledBuffer(bound);
        Span<byte> buffer = direct ? destination : rented.View;
        var position = 0;
        buffer[position++] = (byte)'q';
        buffer[position++] = (byte)'o';
        buffer[position++] = (byte)'i';
        buffer[position++] = (byte)'f';
        WriteInt32BigEndian(buffer, ref position, width);
        WriteInt32BigEndian(buffer, ref position, height);
        buffer[position++] = (byte)channels;
        buffer[position++] = 0; // sRGB

        // 索引表按打包 32 位存放（RGBA 各占一字节），每像素一次 32 位比较代替四次字节比较
        Span<uint> index = stackalloc uint[64];
        uint previous = 0xFF000000u; // R=0 G=0 B=0 A=255
        var run = 0;
        ref var srcRef = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(rgba);
        ref var dstRef = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(buffer);
        var total = width * height;
        var sourceOffset = 0;
        var column = 0;
        var rowPadding = sourceStride - width * 4;

        for (var pixel = 0; pixel < total; pixel++)
        {
            var value = System.Runtime.CompilerServices.Unsafe.ReadUnaligned<uint>(
                ref System.Runtime.CompilerServices.Unsafe.Add(ref srcRef, sourceOffset));
            sourceOffset += 4;
            if (++column == width)
            {
                column = 0;
                sourceOffset += rowPadding;
            }

            if (value == previous)
            {
                run++;
                if (run == 62 || pixel == total - 1)
                {
                    System.Runtime.CompilerServices.Unsafe.Add(ref dstRef, position++) = (byte)(0xC0 | (run - 1));
                    run = 0;
                }

                continue;
            }

            if (run > 0)
            {
                System.Runtime.CompilerServices.Unsafe.Add(ref dstRef, position++) = (byte)(0xC0 | (run - 1));
                run = 0;
            }

            var cr = (byte)value;
            var cg = (byte)(value >> 8);
            var cb = (byte)(value >> 16);
            var ca = (byte)(value >> 24);
            var hash = (cr * 3 + cg * 5 + cb * 7 + ca * 11) & 0x3F;
            if (index[hash] == value)
            {
                System.Runtime.CompilerServices.Unsafe.Add(ref dstRef, position++) = (byte)hash;
            }
            else
            {
                index[hash] = value;
                var pr = (byte)previous;
                var pg = (byte)(previous >> 8);
                var pb = (byte)(previous >> 16);
                var pa = (byte)(previous >> 24);
                var dr = (sbyte)(cr - pr);
                var dg = (sbyte)(cg - pg);
                var db = (sbyte)(cb - pb);
                if (dr is >= -2 and <= 1 && dg is >= -2 and <= 1 && db is >= -2 and <= 1)
                {
                    System.Runtime.CompilerServices.Unsafe.Add(ref dstRef, position++) =
                        (byte)(0x40 | ((dr + 2) << 4) | ((dg + 2) << 2) | (db + 2));
                }
                else if (dg is >= -32 and <= 31 && (dr - dg) is >= -8 and <= 7 && (db - dg) is >= -8 and <= 7)
                {
                    System.Runtime.CompilerServices.Unsafe.Add(ref dstRef, position++) = (byte)(0x80 | (dg + 32));
                    System.Runtime.CompilerServices.Unsafe.Add(ref dstRef, position++) =
                        (byte)(((dr - dg + 8) << 4) | (db - dg + 8));
                }
                else if (ca == pa)
                {
                    System.Runtime.CompilerServices.Unsafe.Add(ref dstRef, position++) = 0xFE;
                    System.Runtime.CompilerServices.Unsafe.Add(ref dstRef, position++) = cr;
                    System.Runtime.CompilerServices.Unsafe.Add(ref dstRef, position++) = cg;
                    System.Runtime.CompilerServices.Unsafe.Add(ref dstRef, position++) = cb;
                }
                else
                {
                    System.Runtime.CompilerServices.Unsafe.Add(ref dstRef, position++) = 0xFF;
                    System.Runtime.CompilerServices.Unsafe.Add(ref dstRef, position++) = cr;
                    System.Runtime.CompilerServices.Unsafe.Add(ref dstRef, position++) = cg;
                    System.Runtime.CompilerServices.Unsafe.Add(ref dstRef, position++) = cb;
                    System.Runtime.CompilerServices.Unsafe.Add(ref dstRef, position++) = ca;
                }
            }

            previous = value;
        }

        for (var i = 0; i < 8; i++) buffer[position++] = (byte)(i == 7 ? 1 : 0);

        if (!direct)
        {
            // 直写模式下 destination.Length >= bound >= position，本分支不可达
            if (destination.Length < position)
            {
                bytesWritten = position;
                error = EncodeError.DestinationTooSmall;
                return false;
            }

            buffer.Slice(0, position).CopyTo(destination);
        }

        bytesWritten = position;
        return true;
    }

    private static bool TryParseHeader(ReadOnlySpan<byte> data, out int width, out int height, out int channels, out DecodeError error)
    {
        width = 0;
        height = 0;
        channels = 0;
        error = DecodeError.None;

        if (data.Length < 14 || data[0] != (byte)'q' || data[1] != (byte)'o' || data[2] != (byte)'i' || data[3] != (byte)'f')
        {
            error = DecodeError.InvalidSignature;
            return false;
        }

        width = data[4] << 24 | data[5] << 16 | data[6] << 8 | data[7];
        height = data[8] << 24 | data[9] << 16 | data[10] << 8 | data[11];
        channels = data[12];
        var colorSpace = data[13];

        if (width <= 0 || height <= 0) { error = DecodeError.InvalidData; return false; }
        if (!ImageSizeLimits.IsValid(width, height)) { error = DecodeError.DimensionTooLarge; return false; }
        if (channels is not (3 or 4)) { error = DecodeError.InvalidData; return false; }
        if (colorSpace > 1) { error = DecodeError.UnsupportedFeature; return false; }
        return true;
    }

    private static int Hash(byte r, byte g, byte b, byte a) => (r * 3 + g * 5 + b * 7 + a * 11) & 0x3F;

    /// <summary>
    /// RUN 段批量写出：同一像素重复 count 次，按行拆段后 <see cref="Span{T}.Fill"/>。
    /// RUN 占判定语料（PhotoLike）87.5% 的像素、129127 个操作码、平均 14 像素，
    /// 逐像素 4 次字节写在这里是纯重复工作。
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static void WriteRunBatch(Span<byte> destination, int stride, int width, byte r, byte g, byte b, byte a, ref int outputOffset, ref int rowRemaining, int count)
    {
        var packed = (uint)(r | (g << 8) | (b << 16) | (a << 24));
        var wide = (ulong)packed | ((ulong)packed << 32);
        ref var dst = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(destination);
        while (count > 0)
        {
            var n = count < rowRemaining ? count : rowRemaining;
            var start = outputOffset;
            // 语料形态决定分支：PhotoLike/UiLow 的 run 中位 9–32 像素，走 Fill；
            // TextLike 的 47 万个 run 全是 2–4 像素，Fill 的 Span 构造与循环设置反超直写。
            if (n == 1)
            {
                System.Runtime.CompilerServices.Unsafe.WriteUnaligned(ref System.Runtime.CompilerServices.Unsafe.Add(ref dst, start), packed);
            }
            else if (n == 2)
            {
                System.Runtime.CompilerServices.Unsafe.WriteUnaligned(ref System.Runtime.CompilerServices.Unsafe.Add(ref dst, start), wide);
            }
            else if (n == 3)
            {
                System.Runtime.CompilerServices.Unsafe.WriteUnaligned(ref System.Runtime.CompilerServices.Unsafe.Add(ref dst, start), wide);
                System.Runtime.CompilerServices.Unsafe.WriteUnaligned(ref System.Runtime.CompilerServices.Unsafe.Add(ref dst, start + 8), packed);
            }
            else if (n == 4)
            {
                System.Runtime.CompilerServices.Unsafe.WriteUnaligned(ref System.Runtime.CompilerServices.Unsafe.Add(ref dst, start), wide);
                System.Runtime.CompilerServices.Unsafe.WriteUnaligned(ref System.Runtime.CompilerServices.Unsafe.Add(ref dst, start + 8), wide);
            }
            else
            {
                System.Runtime.InteropServices.MemoryMarshal
                    .Cast<byte, uint>(destination.Slice(start, n * 4))
                    .Fill(packed);
            }

            outputOffset += n * 4;
            if ((rowRemaining -= n) == 0)
            {
                rowRemaining = width;
                outputOffset += stride - width * 4;
            }

            count -= n;
        }
    }

    /// <summary>写一个像素并推进输出偏移；行末跳过 stride 与行宽的差额（无除法）。</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static void WritePixel(Span<byte> destination, int stride, int width, byte r, byte g, byte b, byte a, ref int outputOffset, ref int rowRemaining)
    {
        // 逐字节写。三次尝试的结论：打包成一次 32 位写更慢（2.71 → 3.29 ms）；
        // ref 直传 + 32 位写也只从 1.38 降到 1.33 ms（3.6%）。写出边际 1.33 ms 对应 6.2 GB/s，
        // 是「2M 次独立 4 字节顺序写」在该缓冲尺寸下的下限（写分配使有效带宽先减半）
        destination[outputOffset] = r;
        destination[outputOffset + 1] = g;
        destination[outputOffset + 2] = b;
        destination[outputOffset + 3] = a;
        outputOffset += 4;
        if (--rowRemaining != 0) return;
        rowRemaining = width;
        outputOffset += stride - width * 4;
    }

    private static void WriteInt32BigEndian(Span<byte> destination, ref int position, int value)
    {
        destination[position++] = (byte)(value >> 24);
        destination[position++] = (byte)(value >> 16);
        destination[position++] = (byte)(value >> 8);
        destination[position++] = (byte)value;
    }
}
