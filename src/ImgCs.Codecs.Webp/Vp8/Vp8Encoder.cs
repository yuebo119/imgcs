namespace ImgCs.Codecs.Webp.Vp8;

using ImgCs.Primitives.Memory;

/// <summary>
/// 最小 VP8 key-frame 编码器：I16/B_PRED 预测、色度三模式、单 token 分区、两段量化、
/// 环路滤波参数与系数概率更新。每个宏块编码后立即用解码侧同一条反量化与逆变换重建到平面，
/// 后续宏块的预测基于重建像素，与 <c>Vp8Decoder</c> 严格对偶。
/// 两遍编码：第一遍按默认系数概率统计 token 树分支，第二遍把更新后的概率写进帧头并重编码。
/// </summary>
internal static partial class Vp8Encoder
{
    /// <summary>诊断：非 null 时在编码结束时拷出 Y 平面重建结果（校验编码器与解码器重建一致）。</summary>
    [ThreadStatic]
    internal static byte[]? CaptureReconstruction;

    private static readonly byte[] Scan = [0, 1, 4, 8, 5, 2, 3, 6, 9, 12, 13, 10, 7, 11, 14, 15];

    private const int SegmentDelta = 8;

    public static bool TryEncode(
        ReadOnlySpan<byte> rgba,
        int width,
        int height,
        int stride,
        int quality,
        Span<byte> output,
        out int written,
        out EncodeError error)
    {
        written = 0;
        if (width <= 0 || height <= 0 || stride < width * 4 || width > 16383 || height > 16383 || quality is < 0 or > 100)
        {
            error = EncodeError.InvalidArgument;
            return false;
        }
        if (rgba.Length < (long)stride * (height - 1) + width * 4L)
        {
            error = EncodeError.InvalidArgument;
            return false;
        }

        if (!ImageSizeLimits.IsValid(width, height))
        {
            error = EncodeError.DimensionTooLarge;
            return false;
        }

        var mbColumns = (width + 15) >> 4;
        var mbRows = (height + 15) >> 4;
        var mbCount = mbColumns * mbRows;
        var quantizer = QualityToQuantizer(quality);

        // 模式头预算：I16 每宏块约 3 字节；B_PRED 额外写 16 个子块模式（树编码最多约 2 字节/模式），
        // 原固定 4096 字节在 512×512 的 B_PRED 全选时会溢出。概率更新最多再加约 1.2 KB。
        // P4-2（2026-12-15）：两缓冲走 BufferPool 分级池，避免每帧在 LOH 新建（1080p 约 12.5 MB/帧）。
        var headerBytes = BufferPool.Rent(mbCount * 64 + 4096);
        // 每宏块最坏约 550 字节（I16：25 块 × 非零系数与符号位）；B_PRED 的 16 个 4×4 块各自编系数
        // （无 Y2 汇总），高熵图每宏块最多约 1.1 KB。1536 留余量；RangeEncoder 的写满保护把
        // 剩余情况转成显式失败而不是越界写。
        var tokenBytes = BufferPool.Rent(mbCount * 1536 + 16384);
        try
        {
            return EncodePools(rgba, width, height, stride, quality, mbColumns, mbRows, mbCount, quantizer, headerBytes, tokenBytes, output, out written, out error);
        }
        finally
        {
            BufferPool.Return(headerBytes);
            BufferPool.Return(tokenBytes);
        }
    }

    private static bool EncodePools(
        ReadOnlySpan<byte> rgba,
        int width,
        int height,
        int stride,
        int quality,
        int mbColumns,
        int mbRows,
        int mbCount,
        int quantizer,
        byte[] headerBytes,
        byte[] tokenBytes,
        Span<byte> output,
        out int written,
        out EncodeError error)
    {
        written = 0;
        var coeffProbs = new byte[Vp8TokenStats.ProbabilityCount];
        Array.Copy(Vp8Tables.DefaultCoeffProbs, coeffProbs, coeffProbs.Length);
        var stats = new Vp8TokenStats();
        using var records = new Vp8AnalysisRecords(mbCount);

        // 第一遍：模式决策、重建、量化与概率统计；不写位流。
        if (!AnalyzePass(
                rgba, width, height, stride, quantizer, coeffProbs, stats, records, out error))
        {
            written = 0; // TP20/G23：失败不回填内部上界长度
            return false;
        }

        stats.ApplyTo(coeffProbs);

        // 第二遍：只按记录写帧头（含概率更新）与 token 分区。
        if (!EmitPass(
                records, width, height, quantizer, coeffProbs,
                headerBytes, tokenBytes, out var headerLength, out var tokenLength, out error))
        {
            written = 0; // TP20/G23：失败不回填内部上界长度
            return false;
        }

        if (!WriteFrame(
                output, width, height, headerLength, tokenLength,
                headerBytes.AsSpan(0, headerLength), tokenBytes.AsSpan(0, tokenLength), out var total))
        {
            // TP04：WriteFrame 返回 -1 哨兵表示首分区超 19 位上限，属尺寸错误而非目标太小。
            if (total < 0)
            {
                written = 0;
                error = EncodeError.DimensionTooLarge;
                return false;
            }

            written = total;
            error = EncodeError.DestinationTooSmall;
            return false;
        }

        written = total;
        error = EncodeError.None;
        return true;
    }
}
