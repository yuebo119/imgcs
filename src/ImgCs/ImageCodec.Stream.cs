// 流式 I/O 入口（ADR-019）：先读满整份输入到池缓冲，再走既有 span 路径。
// 不做真流式解码——九个格式的解析器全部按「整份可见」设计，改造等于重写全部解析器。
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

        if (!TryReadAll(source, options, out var buffer, out var length, out error)) return false;
        try
        {
            return TryDecode(buffer.AsSpan(0, length), out pixels, out info, out error, options);
        }
        finally
        {
            if (buffer.Length > 0) BufferPool.Return(buffer);
        }
    }

    /// <summary>
    /// 解码后写入流（ADR-019）。先按格式算编码上界再一次性写入，
    /// 与 span 入口共用同一条容量计算路径。选项取各格式默认值；
    /// 需要非默认选项时用对应的强类型 span 入口再自行写流。
    /// </summary>
    public static bool TryEncodeStream(
        ReadOnlySpan<byte> rgba,
        int width,
        int height,
        int sourceStride,
        ImageFormat format,
        Stream destination,
        out int bytesWritten,
        out EncodeError error)
    {
        bytesWritten = 0;
        if (destination is null)
        {
            error = EncodeError.InvalidArgument;
            return false;
        }

        var bound = GetMaxEncodedSize(width, height, format);
        if (bound <= 0)
        {
            error = EncodeError.UnsupportedFeature;
            return false;
        }

        var product = new byte[bound];
        if (!TryEncodeWithDefaults(rgba, width, height, sourceStride, format, product, out bytesWritten, out error)) return false;

        destination.Write(product, 0, bytesWritten);
        return true;
    }

    /// <summary>按格式分派到强类型 span 入口，选项取默认值。</summary>
    private static bool TryEncodeWithDefaults(
        ReadOnlySpan<byte> rgba,
        int width,
        int height,
        int sourceStride,
        ImageFormat format,
        Span<byte> destination,
        out int bytesWritten,
        out EncodeError error)
    {
        switch (format)
        {
            case ImageFormat.Png:
                return TryEncodePng(rgba, width, height, sourceStride, PngEncodeOptions.Default, destination, out bytesWritten, out error);
            case ImageFormat.Jpeg:
                return TryEncodeJpeg(rgba, width, height, sourceStride, JpegEncodeOptions.Default, destination, out bytesWritten, out error);
            case ImageFormat.Gif:
                return TryEncodeGif(rgba, width, height, sourceStride, GifEncodeOptions.Default, destination, out bytesWritten, out error);
            case ImageFormat.Bmp:
                return TryEncodeBmp(rgba, width, height, sourceStride, BmpEncodeOptions.Default, destination, out bytesWritten, out error);
            case ImageFormat.Tiff:
                return TryEncodeTiff(rgba, width, height, sourceStride, TiffEncodeOptions.Default, destination, out bytesWritten, out error);
            case ImageFormat.Tga:
                return TryEncodeTga(rgba, width, height, sourceStride, TgaEncodeOptions.Default, destination, out bytesWritten, out error);
            case ImageFormat.Pbm:
                return TryEncodePbm(rgba, width, height, sourceStride, PbmEncodeOptions.Default, destination, out bytesWritten, out error);
            case ImageFormat.Qoi:
                return TryEncodeQoi(rgba, width, height, sourceStride, destination, out bytesWritten, out error);
            case ImageFormat.Webp:
                return TryEncodeWebp(rgba, width, height, sourceStride, destination, out bytesWritten, out error);
            default:
                error = EncodeError.UnsupportedFeature;
                bytesWritten = 0;
                return false;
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
