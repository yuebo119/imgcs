// QOI 编码（qoi 规范：14 字节头 + 操作码流 + 8 字节结束标记）。
// 从 QoiCodec.cs 按职责拆出（file-size 门禁 P-0 同规则），逻辑未变。
using ImgCs.Core;
using ImgCs.Primitives.Memory;

namespace ImgCs.Codecs.Qoi;

internal static partial class QoiCodec
{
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

    private static void WriteInt32BigEndian(Span<byte> destination, ref int position, int value)
    {
        destination[position++] = (byte)(value >> 24);
        destination[position++] = (byte)(value >> 16);
        destination[position++] = (byte)(value >> 8);
        destination[position++] = (byte)value;
    }
}
