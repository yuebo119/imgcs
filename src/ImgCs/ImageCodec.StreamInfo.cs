// 流式 Identify（ADR-037）：从 Stream 渐进读取前缀并调用 TryReadInfo，只在头部信息足够时停止；
// WebP 按 RIFF 块扫描并跳过像素载荷重建最小等价容器，避免把整张图读入缓冲。
using System.Buffers.Binary;
using ImgCs.Codecs.Webp;
using ImgCs.Core;
using ImgCs.Primitives.Memory;

namespace ImgCs;

public static partial class ImageCodec
{
    private const int InfoInitialBuffer = 4096;
    private const long WebpMetadataReadCap = 1 << 20;

    /// <summary>
    /// 从流读取图像头信息（ADR-037）。按需渐进读取，信息足够即停止，不要求把整份输入读入内存；
    /// 结果与对完整字节调用 <see cref="TryReadInfo"/> 一致（WebP 会跳过像素载荷并扫描元数据块）。
    /// </summary>
    /// <remarks>
    /// 输入读取量受 <see cref="DecodeOptions.MaxInputBytes"/> 约束，超限返回
    /// <see cref="DecodeError.DimensionTooLarge"/>；取消返回 <see cref="DecodeError.Cancelled"/>。
    /// 调用后流位置停在实际读取处，不保证位于流末尾。
    /// </remarks>
    public static bool TryReadInfoStream(
        Stream source,
        out ImageInfo info,
        out DecodeError error,
        in DecodeOptions options = default)
    {
        info = default;
        error = DecodeError.None;
        ArgumentNullException.ThrowIfNull(source);
        if (options.CancellationToken.IsCancellationRequested)
        {
            error = DecodeError.Cancelled;
            return false;
        }

        var limit = options.MaxInputBytes;
        if (source.CanSeek)
        {
            var remaining = source.Length - source.Position;
            if (remaining < 0)
            {
                error = DecodeError.InvalidData;
                return false;
            }

            if (remaining > limit)
            {
                error = DecodeError.DimensionTooLarge;
                return false;
            }
        }

        Span<byte> head = stackalloc byte[12];
        var headCount = 0;
        var headWant = (int)Math.Min(head.Length, limit);
        while (headCount < headWant)
        {
            var read = source.Read(head[headCount..]);
            if (read <= 0) break;
            headCount += read;
        }

        var eof = headCount < headWant;
        if (!eof && limit < head.Length && headCount == limit)
        {
            if (source.ReadByte() >= 0)
            {
                error = DecodeError.DimensionTooLarge;
                return false;
            }

            eof = true;
        }

        if (headCount == head.Length && IsRiffWebp(head))
        {
            return TryReadWebpInfoStream(source, head, options, out info, out error);
        }

        if (eof && headCount < 12)
        {
            return TryReadInfo(head[..headCount], out info, out error, options);
        }

        var buffer = Array.Empty<byte>();
        try
        {
            buffer = BufferPool.Rent(InfoInitialBuffer);
            head[..headCount].CopyTo(buffer);
            var total = headCount;
            while (true)
            {
                if (options.CancellationToken.IsCancellationRequested)
                {
                    info = default;
                    error = DecodeError.Cancelled;
                    return false;
                }

                var target = (int)Math.Min(buffer.Length, limit);
                while (!eof && total < target)
                {
                    var read = source.Read(buffer, total, target - total);
                    if (read <= 0)
                    {
                        eof = true;
                        break;
                    }

                    total += read;
                }

                if (total > 0)
                {
                    if (TryReadInfo(buffer.AsSpan(0, total), out info, out error, options)) return true;
                    if (!IsInconclusiveInfoError(error))
                    {
                        info = default;
                        return false;
                    }
                }

                if (eof)
                {
                    info = default;
                    if (total == 0) error = DecodeError.Truncated;
                    return false;
                }

                if (total >= limit)
                {
                    if (source.ReadByte() >= 0)
                    {
                        info = default;
                        error = DecodeError.DimensionTooLarge;
                        return false;
                    }

                    info = default;
                    return false;
                }

                var nextLength = (int)Math.Min((long)buffer.Length * 2, limit);
                if (nextLength <= buffer.Length) nextLength = (int)Math.Min(limit, (long)buffer.Length + InfoInitialBuffer);
                if (nextLength <= buffer.Length)
                {
                    info = default;
                    return false;
                }

                var grown = BufferPool.Rent(nextLength);
                buffer.AsSpan(0, total).CopyTo(grown);
                BufferPool.Return(buffer);
                buffer = grown;
            }
        }
        finally
        {
            if (buffer.Length > 0) BufferPool.Return(buffer);
        }
    }

    private static bool IsRiffWebp(ReadOnlySpan<byte> data) =>
        data.Length >= 12 &&
        data[..4].SequenceEqual("RIFF"u8) &&
        data.Slice(8, 4).SequenceEqual("WEBP"u8);

    private static bool IsInconclusiveInfoError(DecodeError error) =>
        error is DecodeError.Truncated or DecodeError.Incomplete or DecodeError.InvalidData;

    private static bool TryReadWebpInfoStream(
        Stream source,
        ReadOnlySpan<byte> header,
        in DecodeOptions options,
        out ImageInfo info,
        out DecodeError error)
    {
        info = default;
        error = DecodeError.None;
        var riffSize = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(4, 4));
        var riffEnd = 8L + riffSize;
        if (riffEnd < 12)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        if (riffEnd > options.MaxInputBytes)
        {
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        var chunks = new List<(byte[] FourCc, byte[] Payload)>();
        long position = 12;
        var frameCount = 0;
        Span<byte> chunkHeader = stackalloc byte[8];
        while (position + 8 <= riffEnd)
        {
            if (options.CancellationToken.IsCancellationRequested)
            {
                error = DecodeError.Cancelled;
                return false;
            }

            if (!TryReadExact(source, chunkHeader, out error)) return false;
            position += 8;
            var fourCc = chunkHeader[..4];
            var chunkSize = (long)BinaryPrimitives.ReadUInt32LittleEndian(chunkHeader[4..]);
            var padded = chunkSize + (chunkSize & 1);
            if (position + padded > riffEnd)
            {
                error = DecodeError.Truncated;
                return false;
            }

            if (fourCc.SequenceEqual("VP8X"u8))
            {
                if (chunkSize < 10)
                {
                    error = DecodeError.InvalidData;
                    return false;
                }

                if (!TryReadChunkPrefix(source, chunkSize, 10, out var payload, out error)) return false;
                chunks.Add((fourCc.ToArray(), payload));
            }
            else if (fourCc.SequenceEqual("VP8L"u8))
            {
                if (!TryReadChunkPrefix(source, chunkSize, 5, out var payload, out error)) return false;
                chunks.Add((fourCc.ToArray(), payload));
            }
            else if (fourCc.SequenceEqual("VP8 "u8))
            {
                if (!TryReadChunkPrefix(source, chunkSize, 10, out var payload, out error)) return false;
                chunks.Add((fourCc.ToArray(), payload));
            }
            else if (fourCc.SequenceEqual("ALPH"u8))
            {
                if (!TrySkipStream(source, padded, out error)) return false;
                chunks.Add((fourCc.ToArray(), chunkSize > 0 ? new byte[1] : []));
            }
            else if (fourCc.SequenceEqual("ANIM"u8))
            {
                if (chunkSize < 6)
                {
                    error = DecodeError.InvalidData;
                    return false;
                }

                if (!TrySkipStream(source, padded, out error)) return false;
                chunks.Add((fourCc.ToArray(), new byte[6]));
            }
            else if (fourCc.SequenceEqual("ANMF"u8))
            {
                if (chunkSize < 16)
                {
                    error = DecodeError.InvalidData;
                    return false;
                }

                if (!TrySkipStream(source, padded, out error)) return false;
                frameCount++;
                chunks.Add((fourCc.ToArray(), new byte[16]));
            }
            else if (fourCc.SequenceEqual("ICCP"u8))
            {
                if (!TrySkipStream(source, padded, out error)) return false;
                chunks.Add((fourCc.ToArray(), []));
            }
            else if (fourCc.SequenceEqual("EXIF"u8))
            {
                var readLength = (int)Math.Min(chunkSize, WebpMetadataReadCap);
                var payload = new byte[readLength];
                if (readLength > 0 && !TryReadExact(source, payload, out error)) return false;
                if (!TrySkipStream(source, chunkSize - readLength + (chunkSize & 1), out error)) return false;
                chunks.Add((fourCc.ToArray(), payload));
            }
            else
            {
                if (!TrySkipStream(source, padded, out error)) return false;
            }

            position += padded;
        }

        if (frameCount == 0)
        {
            chunks.RemoveAll(static chunk => chunk.FourCc.AsSpan().SequenceEqual("ANMF"u8));
        }

        long syntheticLength = 12;
        foreach (var chunk in chunks)
        {
            syntheticLength += 8 + chunk.Payload.Length + (chunk.Payload.Length & 1);
        }

        if (syntheticLength > int.MaxValue)
        {
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        var synthetic = new byte[(int)syntheticLength];
        synthetic[0] = (byte)'R';
        synthetic[1] = (byte)'I';
        synthetic[2] = (byte)'F';
        synthetic[3] = (byte)'F';
        BinaryPrimitives.WriteUInt32LittleEndian(synthetic.AsSpan(4), (uint)(synthetic.Length - 8));
        synthetic[8] = (byte)'W';
        synthetic[9] = (byte)'E';
        synthetic[10] = (byte)'B';
        synthetic[11] = (byte)'P';
        var cursor = 12;
        foreach (var chunk in chunks)
        {
            chunk.FourCc.CopyTo(synthetic, cursor);
            BinaryPrimitives.WriteUInt32LittleEndian(synthetic.AsSpan(cursor + 4), (uint)chunk.Payload.Length);
            chunk.Payload.CopyTo(synthetic, cursor + 8);
            cursor += 8 + chunk.Payload.Length + (chunk.Payload.Length & 1);
        }

        return TryReadInfo(synthetic, out info, out error, options);
    }

    private static bool TryReadChunkPrefix(Stream source, long chunkSize, int maxBytes, out byte[] payload, out DecodeError error)
    {
        var readLength = (int)Math.Min(chunkSize, maxBytes);
        payload = readLength > 0 ? new byte[readLength] : [];
        if (readLength > 0 && !TryReadExact(source, payload, out error)) return false;
        return TrySkipStream(source, chunkSize - readLength + (chunkSize & 1), out error);
    }

    private static bool TryReadExact(Stream source, Span<byte> destination, out DecodeError error)
    {
        var total = 0;
        while (total < destination.Length)
        {
            var read = source.Read(destination[total..]);
            if (read <= 0)
            {
                error = DecodeError.Truncated;
                return false;
            }

            total += read;
        }

        error = DecodeError.None;
        return true;
    }

    private static bool TrySkipStream(Stream source, long count, out DecodeError error)
    {
        error = DecodeError.None;
        if (count <= 0) return true;
        if (source.CanSeek)
        {
            if (count > source.Length - source.Position)
            {
                error = DecodeError.Truncated;
                return false;
            }

            source.Seek(count, SeekOrigin.Current);
            return true;
        }

        Span<byte> discard = stackalloc byte[2048];
        while (count > 0)
        {
            var want = (int)Math.Min(count, discard.Length);
            var read = source.Read(discard[..want]);
            if (read <= 0)
            {
                error = DecodeError.Truncated;
                return false;
            }

            count -= read;
        }

        return true;
    }
}
