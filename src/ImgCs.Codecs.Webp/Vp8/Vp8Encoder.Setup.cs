// Vp8Encoder 的初始化辅助：量化器配置、帧头写出、平面准备与分段量化。
// 从 Vp8Encoder.cs 拆出（file-size 门禁 P-0），逻辑未变。
namespace ImgCs.Codecs.Webp.Vp8;

internal static partial class Vp8Encoder
{
    // 调用方（WebpLossyEncodeOptions.Quality）已在 init 校验 0..100，入口校验兜住直接调用。
    // 质量 → 量化器映射带 -13 偏移（ADR-026 2026-12-07 阶段 3/4 标定）：系数概率更新把 q75
    // 体积中位从 1.15 降到 0.91，等量预算换回更细的量化器；q75 对应 qi 22，六语料五尺寸的
    // 中位 1.118 / 最差 1.354 / PSNR 最差 -0.457 dB，体积与质量判据同时满足。
    private static int QualityToQuantizer(int quality) => Math.Clamp(127 - (quality * 123 / 100) - 13, 4, 127);

    private static int[] ConfigureDequant(int quantizer)
    {
        var q = Math.Clamp(quantizer, 0, 127);
        return
        [
            2 * Vp8Tables.DcQlookup[q],
            Math.Min(132, Vp8Tables.AcQlookup[q] * 155 / 100),
            Vp8Tables.DcQlookup[q],
            Vp8Tables.AcQlookup[q],
            Math.Min(132, (int)Vp8Tables.DcQlookup[q]),
            Math.Min(132, (int)Vp8Tables.AcQlookup[q]),
        ];
    }

    private static void WriteHeader(Vp8RangeEncoder header, int quantizer, int segmentDelta, byte[] coeffProbs)
    {
        header.WriteBit(128, 0); // color_space
        header.WriteBit(128, 0); // clamping_type
        // segmentation：2 段，段 0 用 base_q + segmentDelta，段 1 用 base_q。
        header.WriteBit(128, 1); // segmentation_enabled
        header.WriteBit(128, 1); // update_mb_segmentation_map
        header.WriteBit(128, 1); // update_segment_feature_data
        header.WriteBit(128, 0); // segment_feature_mode = delta
        header.WriteBit(128, 1); // segment 0 有量化器更新
        header.WriteLiteral(7, segmentDelta);
        header.WriteBit(128, 0); // 正值
        header.WriteBit(128, 0); // segment 1 无更新
        header.WriteBit(128, 0); // segment 2 无更新
        header.WriteBit(128, 0); // segment 3 无更新
        for (var i = 0; i < 4; i++)
        {
            header.WriteBit(128, 0); // 四段环路滤波均不更新
        }

        header.WriteBit(128, 1); // 段概率 0
        header.WriteLiteral(8, 128);
        header.WriteBit(128, 1); // 段概率 1
        header.WriteLiteral(8, 128);
        header.WriteBit(128, 1); // 段概率 2
        header.WriteLiteral(8, 128);

        header.WriteBit(128, 0); // simple_filter
        // 环路滤波强度（ADR-026 阶段 2）：参考编码器按内容自适应选择，本库先用
        // 「量化器映射」的保守估计（q75 → 25，与黑盒参考同档）；0 会关闭滤波，
        // 在块边界留下明显振铃。强度只影响解码端后处理，不改变系数位流。
        header.WriteLiteral(6, Math.Clamp(quantizer / 2 + 8, 0, 63));
        header.WriteLiteral(3, 0); // sharpness
        header.WriteBit(128, 0); // loop_filter_adj_enable
        header.WriteLiteral(2, 0); // token_partition_count = 1
        header.WriteLiteral(7, quantizer);
        header.WriteDelta(0);
        header.WriteDelta(0);
        header.WriteDelta(0);
        header.WriteDelta(0);
        header.WriteDelta(0);
        header.WriteBit(128, 0); // refresh_entropy_probs
        // 系数概率更新（RFC 6386 §13.4）：第二遍编码把第一遍统计出的表写进关键帧头，
        // token 分区随即使用更新表。未变化的条目只写 1 位「不更新」。
        for (var i = 0; i < Vp8TokenStats.ProbabilityCount; i++)
        {
            if (coeffProbs[i] != Vp8Tables.DefaultCoeffProbs[i])
            {
                header.WriteBit(Vp8Tables.CoeffUpdateProbs[i], 1);
                header.WriteLiteral(8, coeffProbs[i]);
            }
            else
            {
                header.WriteBit(Vp8Tables.CoeffUpdateProbs[i], 0);
            }
        }

        header.WriteBit(128, 0); // mb_no_skip_coeff = 0
    }

    /// <summary>与解码器 ClearPlanes 同形态：平面填 127、左边界列 129、左上角 127。</summary>
    private static void ClearPlanes(Span<byte> y, int yStride, int yHeight, Span<byte> u, Span<byte> v, int uvStride, int uvHeight)
    {
        y.Fill(127);
        for (var row = 0; row < yHeight + 2; row++) y[row * yStride] = 129;
        y[0] = 127;

        u.Fill(127);
        v.Fill(127);
        for (var row = 0; row < uvHeight + 2; row++)
        {
            u[row * uvStride] = 129;
            v[row * uvStride] = 129;
        }

        u[0] = 127;
        v[0] = 127;
    }

    private static void ConvertToYCbCr(
        ReadOnlySpan<byte> rgba,
        int width,
        int height,
        int stride,
        Span<byte> y,
        int yStride,
        Span<byte> u,
        Span<byte> v,
        int uvStride,
        int mbColumns,
        int mbRows)
    {
        var paddedWidth = mbColumns * 16;
        var paddedHeight = mbRows * 16;

        for (var py = 0; py < paddedHeight; py++)
        {
            var sourceRow = py < height ? py : height - 1;
            for (var px = 0; px < paddedWidth; px++)
            {
                var sourceColumn = px < width ? px : width - 1;
                var o = sourceRow * stride + sourceColumn * 4;
                var r = rgba[o];
                var g = rgba[o + 1];
                var b = rgba[o + 2];
                // BT.601 limited range：Y ∈ [16, 235]，色度 ∈ [16, 240]（解码器按 (y-16) 反算）。
                y[(py + 1) * yStride + px + 1] = Clamp((16839 * r + 33059 * g + 6420 * b + 1081344) >> 16);
            }
        }

        // 色度 2×2 平均下采样（与解码器双线性上采样配对）。
        var chromaWidth = mbColumns * 8;
        var chromaHeight = mbRows * 8;
        for (var cy = 0; cy < chromaHeight; cy++)
        {
            for (var cx = 0; cx < chromaWidth; cx++)
            {
                var sumR = 0;
                var sumG = 0;
                var sumB = 0;
                for (var dy = 0; dy < 2; dy++)
                {
                    var sy = cy * 2 + dy;
                    var sourceRow = sy < height ? sy : height - 1;
                    for (var dx = 0; dx < 2; dx++)
                    {
                        var sx = cx * 2 + dx;
                        var sourceColumn = sx < width ? sx : width - 1;
                        var o = sourceRow * stride + sourceColumn * 4;
                        sumR += rgba[o];
                        sumG += rgba[o + 1];
                        sumB += rgba[o + 2];
                    }
                }

                // 8421376 = 128*65536 + 32768，已含色度中心 128 与四舍五入；先算 4 像素和再 >>2 平均。
                u[(cy + 1) * uvStride + cx + 1] = Clamp((-9719 * sumR - 19081 * sumG + 28800 * sumB + (8421376 << 2)) >> 18);
                v[(cy + 1) * uvStride + cx + 1] = Clamp((28800 * sumR - 24116 * sumG - 4684 * sumB + (8421376 << 2)) >> 18);
            }
        }
    }

    /// <summary>
    /// 分段量化（RFC 6386 第 10 节）：按亮度宏块方差二分，低方差段（背景、平坦区）用更粗的
    /// 量化器，高方差段（纹理）保持基础量化器。量化矩阵本身不变（仍是规范写死的 6 个标量），
    /// 只有 base_q 的整数偏移，因此不生成新表，不属于 C-07 排除的「按图像内容生成量化表」。
    /// </summary>
    private static void ComputeSegments(
        ReadOnlySpan<byte> y,
        int yStride,
        int mbColumns,
        int mbRows,
        int quantizer,
        int segmentDelta,
        int[] dequantBase,
        out byte[] mbSegment,
        out int[][] dequantBySegment,
        out byte[] segmentProbs)
    {
        var mbCount = mbColumns * mbRows;
        var variance = new int[mbCount];
        for (var mbRowScan = 0; mbRowScan < mbRows; mbRowScan++)
        {
            for (var mbColumnScan = 0; mbColumnScan < mbColumns; mbColumnScan++)
            {
                var sum = 0;
                var sumSquares = 0;
                var xScan = mbColumnScan * 16;
                var yScan = mbRowScan * 16;
                for (var py = 0; py < 16; py++)
                {
                    var rowBase = (yScan + py + 1) * yStride + xScan + 1;
                    for (var px = 0; px < 16; px++)
                    {
                        var value = y[rowBase + px];
                        sum += value;
                        sumSquares += value * value;
                    }
                }

                // 256 × 方差（整数化）：256·Σx² − (Σx)²
                variance[(mbRowScan * mbColumns) + mbColumnScan] = (256 * sumSquares) - (sum * sum);
            }
        }

        var sortedVariance = (int[])variance.Clone();
        Array.Sort(sortedVariance);
        var medianVariance = sortedVariance[mbCount / 2];
        mbSegment = new byte[mbCount];
        for (var i = 0; i < mbCount; i++)
        {
            mbSegment[i] = variance[i] > medianVariance ? (byte)1 : (byte)0;
        }

        // 段 0 用 base+delta、段 1 用 base；头部按此顺序写段量化器，不可对调。
        dequantBySegment = new int[2][];
        dequantBySegment[0] = ConfigureDequant(Math.Clamp(quantizer + segmentDelta, 0, 127));
        dequantBySegment[1] = dequantBase;
        segmentProbs = new byte[3];
        segmentProbs.AsSpan().Fill(128);
    }

    /// <summary>frame tag 与首部/ token 分区的写出；返回 false 表示目标太小（written 回填所需长度）。</summary>
    private static bool WriteFrame(
        Span<byte> output,
        int width,
        int height,
        int headerLength,
        int tokenLength,
        ReadOnlySpan<byte> headerBytes,
        ReadOnlySpan<byte> tokenBytes,
        out int written)
    {
        // TP04/P0-G08：first_part_size 是 19 位字段（RFC 6386 §9.1），headerLength 超限时
        // 左移溢出截断，解码端按错误分区长度错位解析。返回哨兵 -1 区分于「目标太小」，
        // 调用方据此报 DimensionTooLarge 而非 DestinationTooSmall。
        if (headerLength > 0x7FFFF)
        {
            written = -1;
            return false;
        }

        var total = 10 + headerLength + tokenLength;
        if (output.Length < total)
        {
            written = total;
            return false;
        }

        // RFC 6386 §9.1 frame tag：bit 0 frame_type=0（keyframe）、bits 1-3 version=0、
        // bit 4 show_frame=1、bits 5-23 first_part_size。漏写 show_frame 会让标准解码器把首帧判为不可见。
        var tag = (headerLength << 5) | 0x10;
        output[0] = (byte)tag;
        output[1] = (byte)(tag >> 8);
        output[2] = (byte)(tag >> 16);
        output[3] = 0x9D;
        output[4] = 0x01;
        output[5] = 0x2A;
        output[6] = (byte)width;
        output[7] = (byte)(width >> 8);
        output[8] = (byte)height;
        output[9] = (byte)(height >> 8);
        headerBytes.CopyTo(output[10..]);
        tokenBytes.CopyTo(output[(10 + headerLength)..]);

        written = total;
        return true;
    }
}
