// zlib 编码的档位自适应（TIFF-deflate 与 PNG 共用）。
//
// 背景：BCL zlib 在「不可压缩」内容上会用完整级别的 lazy 匹配去确认「压不动」，
// 代价是纯拷贝的数十倍（实测 6.22 MB 白噪：Optimal 129.9 ms / NoCompression 3.9 ms），
// 而两者最终都输出 stored blocks，产物体积差 950 B（0.015%）。
// 也就是那 126 ms 买不到任何压缩率。
//
// 判据：用 Fastest 试压样本，压缩率 ≥ 90% 即视为不可压缩。实测分离度充分
// （白噪全部样本 1.00–1.06，最接近的可压缩语料 Gradient 为 0.59），
// 且方向安全——判「可压缩」只会走回 Optimal，不会误伤体积。
//
// 采样：先压 4 KB 快筛（可压缩内容在此就返回，额外成本约 0.03 ms），
// 快筛通过后再均匀抽 8 段 × 32 KB 逐段确认，全部 ≥ 90% 才切 NoCompression。
using System.IO.Compression;
using System.Runtime.InteropServices;
using ImgCs.Core.Compression;
using ImgCs.Primitives.Memory;

namespace ImgCs.Core;

internal static class ZlibCompressor
{
    /// <summary>压缩率阈值：压缩后 / 原始 ≥ 该值视为不可压缩。</summary>
    private const double IncompressibleRate = 0.90;

    private const int QuickProbeBytes = 4096;
    private const int ConfirmProbeBytes = 32768;
    private const int ConfirmProbes = 8;

    /// <summary>最小判定长度：更短的内容压缩成本本身有限，且采样无代表性。</summary>
    private const int MinimumLength = QuickProbeBytes * 2;

    /// <summary>
    /// 压缩并返回池租借的缓冲与有效长度（调用方负责 <see cref="BufferPool.Return"/>）。
    /// 不可压缩内容走 NoCompression，产物仍是合法 zlib 流（stored blocks）。
    /// 返回裸数组是有意为之：PNG/TIFF 调用方把压缩结果与 LZW 等编码器的 byte[] 放在同一变量里统一归还，
    /// PooledBuffer（ref struct）无法与该生命周期共存。
    /// </summary>
    public static byte[] Compress(ReadOnlySpan<byte> raw, out int length, CompressionLevel preferredLevel = CompressionLevel.Optimal)
    {
        // stored block 每 65535 字节最多 5 字节块头，另加 2 字节 zlib 头与 4 字节 adler32。
        var headroom = 1024 + raw.Length / 8192;
        var buffer = BufferPool.Rent(raw.Length + headroom);
        using var output = new MemoryStream(buffer, writable: true);
        var level = IsIncompressible(raw) ? CompressionLevel.NoCompression : preferredLevel;
        using (var zlib = new ZLibStream(output, level, leaveOpen: true))
        {
            zlib.Write(raw);
        }

        length = (int)output.Position;
        return buffer;
    }

    /// <summary>
    /// 直写目标的压缩：让 zlib 直接写进 <paramref name="destination"/> 的 [offset, offset+count) 区间，
    /// 省掉「压进池缓冲再拷进目标」的一次整产物往返（8.3 MB 级）。
    /// 与 <see cref="Compress"/> 同一实现、同一级别，产物逐字节一致；失败时返回 false 由调用方回退。
    /// </summary>
    public static bool TryCompressTo(ReadOnlySpan<byte> raw, byte[] destination, int offset, int count, out int length, CompressionLevel preferredLevel = CompressionLevel.Optimal)
    {
        var result = CompressTo(raw, destination, offset, count, preferredLevel);
        length = result.BytesWritten;
        return result.Status == OperationStatus.Done;
    }

    /// <summary>
    /// 直写目标的压缩，返回消费量、写出量与结构化状态。旧 <see cref="TryCompressTo"/>
    /// 保留为布尔包装，供现有调用方使用。
    /// </summary>
    public static CompressionOperation CompressTo(ReadOnlySpan<byte> raw, byte[] destination, int offset, int count, CompressionLevel preferredLevel = CompressionLevel.Optimal)
    {
        if (offset < 0 || count < 0 || offset > destination.Length || count > destination.Length - offset)
        {
            return new CompressionOperation(0, 0, OperationStatus.DestinationTooSmall);
        }

        var level = IsIncompressible(raw) ? CompressionLevel.NoCompression : preferredLevel;
        try
        {
            using var output = new MemoryStream(destination, offset, count, writable: true);
            using (var zlib = new ZLibStream(output, level, leaveOpen: true))
            {
                zlib.Write(raw);
            }

            return new CompressionOperation(raw.Length, (int)output.Position, OperationStatus.Done);
        }
        catch (NotSupportedException)
        {
            // 目标容量不足（MemoryStream 包固定数组不可扩容）
            return new CompressionOperation(0, 0, OperationStatus.DestinationTooSmall);
        }
        catch (System.IO.InvalidDataException)
        {
            return new CompressionOperation(0, 0, OperationStatus.InvalidData);
        }
    }

    private static bool IsIncompressible(ReadOnlySpan<byte> raw)
    {
        if (raw.Length < MinimumLength) return false;
        if (ProbeRate(raw[..QuickProbeBytes]) < IncompressibleRate) return false;

        for (var i = 0; i < ConfirmProbes; i++)
        {
            var probeBytes = Math.Min(ConfirmProbeBytes, raw.Length / ConfirmProbes);
            var offset = (int)((long)i * (raw.Length - probeBytes) / ConfirmProbes);
            if (ProbeRate(raw.Slice(offset, probeBytes)) < IncompressibleRate) return false;
        }

        return true;
    }

    /// <summary>对一段样本做 Fastest 试压，返回「压缩后 / 原始」比率。</summary>
    private static double ProbeRate(ReadOnlySpan<byte> sample)
    {
        // Fastest 对不可压缩数据的上界约 1.05×（实测），缓存 2× 留足余量。
        var probe = BufferPool.Rent(sample.Length * 2);
        try
        {
            using var sink = new MemoryStream(probe, writable: true);
            using (var zlib = new ZLibStream(sink, CompressionLevel.Fastest, leaveOpen: true))
            {
                zlib.Write(sample);
            }

            return (double)sink.Position / sample.Length;
        }
        finally
        {
            BufferPool.Return(probe);
        }
    }
}