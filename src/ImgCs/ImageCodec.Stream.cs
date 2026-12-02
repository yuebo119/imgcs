// 流式解码入口（ADR-019 / ADR-021）：先读满整份输入到池缓冲，再走既有 span 路径。
// 不做真流式解码——九个格式的解析器全部按「整份可见」设计，改造等于重写全部解析器。
// 编码侧不提供 Stream 入口：调用方用 GetMaxEncodedSize + 强类型 span 入口 + Stream.Write。
using ImgCs.Primitives.Memory;

namespace ImgCs;

public static partial class ImageCodec
{
    /// <summary>单次流式读取的默认缓冲步长。</summary>
    private const int StreamReadChunk = 81920;

    /// <summary>
    /// 从流读取并解码（ADR-019）。先读满整份输入再解码，<b>不保证零分配</b>：
    /// 内部需要一块容纳全部输入的缓冲。零分配承诺（NFR-02）只对 span 入口成立。
    /// </summary>
    /// <remarks>
    /// 输入长度受 <see cref="DecodeOptions.MaxInputBytes"/> 约束，超限返回
    /// <see cref="DecodeError.DimensionTooLarge"/>，不无界读取。
    /// 流可 seek 时按 <c>Length</c> 预分配，不可 seek 时按块增长。
    /// </remarks>
    public static bool TryDecodeStream(
        Stream source,
        out byte[] pixels,
        out ImageInfo info,
        out DecodeError error,
        in DecodeOptions options = default)
    {
        pixels = [];
        info = default;
        if (source is null)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        // 失败路径（截断、超限、流异常）同样会带出已租借的数组，统一由 finally 归还。
        var buffer = Array.Empty<byte>();
        try
        {
            if (!TryReadAll(source, options, out buffer, out var length, out error)) return false;
            return TryDecode(buffer.AsSpan(0, length), out pixels, out info, out error, options);
        }
        finally
        {
            if (buffer.Length > 0) BufferPool.Return(buffer);
        }
    }

    /// <summary>
    /// 读满整份输入。可 seek 时按 <c>Length</c> 预分配；否则按块增长，
    /// 每次扩容前先校验 <see cref="DecodeOptions.MaxInputBytes"/> 上限。
    /// </summary>
    private static bool TryReadAll(Stream source, in DecodeOptions options, out byte[] buffer, out int length, out DecodeError error)
    {
        buffer = [];
        length = 0;
        error = DecodeError.None;
        var limit = options.MaxInputBytes;

        try
        {
            if (source.CanSeek)
            {
                var remaining = source.Length - source.Position;
                if (remaining < 0)
                {
                    error = DecodeError.InvalidData;
                    return false;
                }

                if (remaining > limit || remaining > int.MaxValue)
                {
                    error = DecodeError.DimensionTooLarge;
                    return false;
                }

                var size = (int)remaining;
                if (size == 0)
                {
                    error = DecodeError.Truncated;
                    return false;
                }

                buffer = BufferPool.Rent(size);
                var offset = 0;
                while (offset < size)
                {
                    var read = source.Read(buffer, offset, size - offset);
                    if (read <= 0) break;
                    offset += read;
                }

                length = offset;
                if (length < size)
                {
                    error = DecodeError.Truncated;
                    return false;
                }

                return true;
            }

            // 不可 seek：按块增长。
            buffer = BufferPool.Rent(StreamReadChunk);
            var total = 0;
            while (true)
            {
                if (total == buffer.Length)
                {
                    var next = (long)buffer.Length * 2;
                    if (next > limit || next > int.MaxValue)
                    {
                        error = DecodeError.DimensionTooLarge;
                        return false;
                    }

                    var grown = BufferPool.Rent((int)next);
                    buffer.AsSpan(0, total).CopyTo(grown);
                    BufferPool.Return(buffer);
                    buffer = grown;
                }

                var read = source.Read(buffer, total, buffer.Length - total);
                if (read <= 0) break;
                total += read;
                if (total > limit)
                {
                    error = DecodeError.DimensionTooLarge;
                    return false;
                }
            }

            length = total;
            if (length == 0)
            {
                error = DecodeError.Truncated;
                return false;
            }

            return true;
        }
        catch (IOException)
        {
            error = DecodeError.Incomplete;
            return false;
        }
        catch (NotSupportedException)
        {
            error = DecodeError.UnsupportedFeature;
            return false;
        }
    }
}
