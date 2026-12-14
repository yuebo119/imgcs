// QOI 解码（qoi 规范：14 字节头 + 操作码流 + 8 字节结束标记）。
// 编码部分在 QoiCodec.Encode.cs（同类型按职责分片）。
using ImgCs.Core;

namespace ImgCs.Codecs.Qoi;

internal static partial class QoiCodec
{
    public static bool TryDecode(in DecodeRequest request, out DecodeResult result)
    {
        var data = request.Input;
        if (!TryParseHeader(data, out var width, out var height, out var channels, out var error))
        {
            result = DecodeResult.Failure(error);
            return false;
        }

        var info = new ImageInfo(ImageFormat.Qoi, width, height, 8, hasAlpha: channels == 4, isInterlaced: false,
            orientation: 1, hasIccProfile: false, isGrayscale: false, isLossless: true, frameCount: 1);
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
                        // TP20/G24：声明像素数之外的 RUN 是畸形流，不能静默截断后继续当成功解码。
                        if (pixel + run > total) { error = DecodeError.InvalidData; result = DecodeResult.Failure(error); return false; }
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

    // TP10/P0-G07：公式 long 化防回绕。
    public static int GetMaxEncodedSize(int width, int height)
    {
        var total = 14L + (long)width * height * 5 + 8;
        return total > int.MaxValue ? int.MaxValue : (int)total;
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
        if (!ImageSizeLimits.IsValidAboveDefault(width, height)) { error = DecodeError.DimensionTooLarge; return false; }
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
}
