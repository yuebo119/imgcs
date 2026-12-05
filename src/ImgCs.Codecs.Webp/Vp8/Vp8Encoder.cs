using ImgCs.Primitives.Memory;

namespace ImgCs.Codecs.Webp.Vp8;

/// <summary>
/// 最小 VP8 key-frame 编码器：全部宏块 I16（DC）预测、色度 DC 预测、单 token 分区、
/// 单一基础量化器、不写环路滤波。每个宏块编码后立即用解码侧同一条反量化与逆变换
/// 重建到平面，后续宏块的预测基于重建像素，与 <c>Vp8Decoder</c> 严格对偶。
/// 范围与限制见 ADR-015。
/// </summary>
internal static partial class Vp8Encoder
{
    private static readonly byte[] Scan = [0, 1, 4, 8, 5, 2, 3, 6, 9, 12, 13, 10, 7, 11, 14, 15];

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
        var yStride = mbColumns * 16 + 2;
        var yHeight = mbRows * 16;
        var uvStride = mbColumns * 8 + 2;
        var uvHeight = mbRows * 8;
        var quantizer = QualityToQuantizer(quality);

        using var yOwner = new PooledBuffer((yHeight + 2) * yStride);
        using var uOwner = new PooledBuffer((uvHeight + 2) * uvStride);
        using var vOwner = new PooledBuffer((uvHeight + 2) * uvStride);
        // 模式头预算：I16 每宏块约 3 字节；B_PRED 额外写 16 个子块模式（树编码最多约 2 字节/模式），
        // 原固定 4096 字节在 512×512 的 B_PRED 全选时会溢出。
        var headerBytes = new byte[mbCount * 64 + 4096];
        // 每宏块最坏约 550 字节（I16：25 块 × 非零系数与符号位）；B_PRED 的 16 个 4×4 块各自编系数
        // （无 Y2 汇总），高熵图每宏块最多约 1.1 KB。1536 留余量；RangeEncoder 的写满保护把
        // 剩余情况转成显式失败而不是越界写。
        var tokenBytes = new byte[mbCount * 1536 + 16384];
        var y = yOwner.View;
        var u = uOwner.View;
        var v = vOwner.View;
        ClearPlanes(y, yStride, yHeight, u, v, uvStride, uvHeight);
        ConvertToYCbCr(rgba, width, height, stride, y, yStride, u, v, uvStride, mbColumns, mbRows);

        var header = new Vp8RangeEncoder(headerBytes, 0);
        var tokens = new Vp8RangeEncoder(tokenBytes, 0);
        WriteHeader(header, quantizer);

        var dequant = ConfigureDequant(quantizer);
        var aboveYNonZero = new byte[mbColumns * 4];
        var leftYNonZero = new byte[4];
        var aboveUNonZero = new byte[mbColumns * 2];
        var leftUNonZero = new byte[2];
        var aboveVNonZero = new byte[mbColumns * 2];
        var leftVNonZero = new byte[2];
        var aboveY2NonZero = new byte[mbColumns];
        byte leftY2NonZero = 0;

        var prediction = new byte[256];
        var residual = new int[256];
        var yCoeffs = new int[256];
        var y2 = new int[16];
        var y2Quantized = new int[16];
        var y2Dequantized = new int[16];
        var dcRecon = new int[16];
        var chromaPrediction = new byte[64];
        var chromaResidual = new int[64];
        var chromaCoeffs = new int[64];
        var block = new int[16];
        var recon = new int[16];
        var prediction4 = new byte[16];
        var bpModes = new byte[16];
        var bpTopRight = new byte[4];
        var aboveBModes = new byte[mbColumns * 4];
        var leftBModes = new byte[4];

        for (var mbRow = 0; mbRow < mbRows; mbRow++)
        {
            leftYNonZero.AsSpan().Clear();
            leftUNonZero.AsSpan().Clear();
            leftVNonZero.AsSpan().Clear();
            leftBModes.AsSpan().Clear();
            leftY2NonZero = 0;
            for (var mbColumn = 0; mbColumn < mbColumns; mbColumn++)
            {
                var x0 = mbColumn * 16;
                var y0 = mbRow * 16;

                // 阶段 1 模式决策（SAD）：I16 DC 与 B_PRED 十模式逐块比较，取较小者。
                // 16×16 四模式实测体积只降 0.15%、编码耗时升 20%（W1-2b 数据），按 <5% 纪律回退到 DC；
                // 四模式内核保留在 Vp8Prediction，供阶段 3 的 RD 模式选择复用。
                var i16Sad = int.MaxValue;
                var i16Mode = 0;
                for (var mode = 0; mode < 1; mode++)
                {
                    Vp8Prediction.Predict16(y, yStride, x0, y0, mode, prediction);
                    var sad = 0;
                    for (var py = 0; py < 16; py++)
                    {
                        for (var px = 0; px < 16; px++)
                        {
                            sad += Math.Abs(y[(y0 + py + 1) * yStride + x0 + px + 1] - prediction[py * 16 + px]);
                        }
                    }

                    if (sad < i16Sad)
                    {
                        i16Sad = sad;
                        i16Mode = mode;
                    }
                }

                // 恢复选中模式的预测，供 I16 编码分支复用。
                Vp8Prediction.Predict16(y, yStride, x0, y0, i16Mode, prediction);

                for (var i = 0; i < 4; i++)
                {
                    if (y0 == 0) bpTopRight[i] = 127;
                    else if (mbColumn == mbColumns - 1) bpTopRight[i] = y[y0 * yStride + x0 + 16];
                    else bpTopRight[i] = y[y0 * yStride + x0 + 16 + i + 1];
                }

                var bpSad = 0;
                for (var b = 0; b < 16; b++)
                {
                    var bx = b & 3;
                    var by = b >> 2;
                    var px0 = x0 + bx * 4;
                    var py0 = y0 + by * 4;
                    var bestSad = int.MaxValue;
                    byte bestMode = 0;
                    for (var mode = 0; mode < 10; mode++)
                    {
                        Vp8Prediction.Predict4(y, yStride, px0, py0, mode, bpTopRight, prediction4);
                        var sad = 0;
                        for (var row = 0; row < 4; row++)
                        {
                            for (var col = 0; col < 4; col++)
                            {
                                sad += Math.Abs(y[(py0 + row + 1) * yStride + px0 + col + 1] - prediction4[row * 4 + col]);
                            }
                        }

                        if (sad < bestSad)
                        {
                            bestSad = sad;
                            bestMode = (byte)mode;
                        }
                    }

                    bpModes[b] = bestMode;
                    bpSad += bestSad;
                }

                if (bpSad < i16Sad)
                {
                    header.WriteTree(Vp8Tables.KfYModeTree, Vp8Tables.KfYModeProb, 4);
                    for (var b = 0; b < 16; b++)
                    {
                        var aboveMode = b >= 4 ? bpModes[b - 4] : aboveBModes[mbColumn * 4 + (b & 3)];
                        var leftMode = b % 4 == 0 ? leftBModes[b >> 2] : bpModes[b - 1];
                        header.WriteTree(Vp8Tables.BModeTree, Vp8Tables.KfBModeProb.AsSpan((aboveMode * 10 + leftMode) * 9, 9), bpModes[b]);
                    }

                    header.WriteTree(Vp8Tables.UvModeTree, Vp8Tables.KfUvModeProb, 0);

                    for (var b = 0; b < 16; b++)
                    {
                        var bx = b & 3;
                        var by = b >> 2;
                        var px0 = x0 + bx * 4;
                        var py0 = y0 + by * 4;
                        Vp8Prediction.Predict4(y, yStride, px0, py0, bpModes[b], bpTopRight, prediction4);
                        for (var row = 0; row < 4; row++)
                        {
                            for (var col = 0; col < 4; col++)
                            {
                                block[row * 4 + col] = y[(py0 + row + 1) * yStride + px0 + col + 1] - prediction4[row * 4 + col];
                            }
                        }

                        ForwardDct4x4(block, block);
                        for (var k = 0; k < 16; k++)
                        {
                            block[k] = Quantize(block[k], k == 0 ? dequant[2] : dequant[3]);
                        }

                        var acContext = leftYNonZero[by] + aboveYNonZero[mbColumn * 4 + bx];
                        var acNonZero = HasNonZero(block);
                        WriteBlock(tokens, plane: 3, firstCoefficient: 0, acContext, block, acNonZero);
                        leftYNonZero[by] = acNonZero ? (byte)1 : (byte)0;
                        aboveYNonZero[mbColumn * 4 + bx] = leftYNonZero[by];

                        for (var k = 0; k < 16; k++)
                        {
                            block[k] *= k == 0 ? dequant[2] : dequant[3];
                        }

                        Vp8Decoder.InverseDct(block, recon);
                        for (var row = 0; row < 4; row++)
                        {
                            for (var col = 0; col < 4; col++)
                            {
                                y[(py0 + row + 1) * yStride + px0 + col + 1] = Clamp(prediction4[row * 4 + col] + recon[row * 4 + col]);
                            }
                        }

                        aboveBModes[mbColumn * 4 + bx] = bpModes[b];
                        leftBModes[by] = bpModes[b];
                    }

                    // ---- 色度：8×8 DC 预测 → 4 个 4×4 DCT（与 I16 路径相同） ----
                    for (var plane = 0; plane < 2; plane++)
                    {
                        var planeData = plane == 0 ? u : v;
                        var aboveNonZero = plane == 0 ? aboveUNonZero : aboveVNonZero;
                        var leftNonZero = plane == 0 ? leftUNonZero : leftVNonZero;
                        var cx0 = mbColumn * 8;
                        var cy0 = mbRow * 8;

                        PredictDc8(planeData, uvStride, cx0, cy0, chromaPrediction);
                        GatherChromaResidual(planeData, uvStride, cx0, cy0, chromaPrediction, chromaResidual);

                        for (var j = 0; j < 4; j++)
                        {
                            var bx = j & 1;
                            var by = j >> 1;
                            for (var row = 0; row < 4; row++)
                            {
                                for (var col = 0; col < 4; col++)
                                {
                                    var px = bx * 4 + col;
                                    var py = by * 4 + row;
                                    block[row * 4 + col] = chromaResidual[py * 8 + px];
                                }
                            }

                            ForwardDct4x4(block, block);
                            for (var i = 0; i < 16; i++)
                            {
                                block[i] = Quantize(block[i], i == 0 ? dequant[4] : dequant[5]);
                            }

                            var context = leftNonZero[by] + aboveNonZero[mbColumn * 2 + bx];
                            var nonZero = HasNonZero(block);
                            WriteBlock(tokens, plane: 2, firstCoefficient: 0, context, block, nonZero);
                            leftNonZero[by] = nonZero ? (byte)1 : (byte)0;
                            aboveNonZero[mbColumn * 2 + bx] = leftNonZero[by];

                            for (var i = 0; i < 16; i++)
                            {
                                block[i] *= i == 0 ? dequant[4] : dequant[5];
                            }

                            Vp8Decoder.InverseDct(block, recon);
                            for (var row = 0; row < 4; row++)
                            {
                                for (var col = 0; col < 4; col++)
                                {
                                    var px = bx * 4 + col;
                                    var py = by * 4 + row;
                                    planeData[(cy0 + py + 1) * uvStride + cx0 + px + 1] =
                                        Clamp(chromaPrediction[py * 8 + px] + recon[row * 4 + col]);
                                }
                            }
                        }
                    }

                    continue;
                }

                // 宏块头：无分段、无 skip 标志（mb_no_skip_coeff=0），Y 用决策选中的 I16 模式。
                header.WriteTree(Vp8Tables.KfYModeTree, Vp8Tables.KfYModeProb, i16Mode);
                header.WriteTree(Vp8Tables.UvModeTree, Vp8Tables.KfUvModeProb, 0);
                // I16 的 16 个子块模式上下文按解码器映射填（yMode 0→B_DC、1→B_TM、2→B_VE、3→B_HE），
                // 填错会让下一个宏块的 B 模式概率行错位，表现为重建严重偏移。
                var i16BMode = i16Mode switch { 0 => 0, 1 => 2, 2 => 3, _ => 1 };
                for (var i = 0; i < 4; i++)
                {
                    leftBModes[i] = (byte)i16BMode;
                    aboveBModes[mbColumn * 4 + i] = (byte)i16BMode;
                }

                // ---- 亮度：16×16 预测（决策选中模式）→ 16 个 4×4 DCT → WHT ----
                GatherResidual(y, yStride, x0, y0, prediction, residual);
                TransformY(residual, yCoeffs, y2);
                for (var b = 0; b < 16; b++)
                {
                    for (var i = 1; i < 16; i++)
                    {
                        yCoeffs[b * 16 + i] = Quantize(yCoeffs[b * 16 + i], dequant[3]);
                    }
                }

                var y2Context = leftY2NonZero + aboveY2NonZero[mbColumn];
                for (var i = 0; i < 16; i++)
                {
                    y2Quantized[i] = Quantize(y2[i], i == 0 ? dequant[0] : dequant[1]);
                }

                var y2NonZero = HasNonZero(y2Quantized);
                WriteBlock(tokens, plane: 1, firstCoefficient: 0, y2Context, y2Quantized, y2NonZero);
                leftY2NonZero = y2NonZero ? (byte)1 : (byte)0;
                aboveY2NonZero[mbColumn] = leftY2NonZero;

                // 重建 DC：反量化 → 逆 WHT，得到每块 DC 的加性项。
                Vp8Decoder.DequantizeBlock(y2Quantized, dequant[0], dequant[1], y2Dequantized);
                Vp8Decoder.InverseWht(y2Dequantized, dcRecon);

                for (var b = 0; b < 16; b++)
                {
                    var bx = b & 3;
                    var by = b >> 2;
                    var acContext = leftYNonZero[by] + aboveYNonZero[mbColumn * 4 + bx];
                    var acNonZero = false;
                    for (var i = 1; i < 16; i++)
                    {
                        if (yCoeffs[b * 16 + i] != 0)
                        {
                            acNonZero = true;
                            break;
                        }
                    }

                    WriteBlock(tokens, plane: 0, firstCoefficient: 1, acContext, yCoeffs.AsSpan(b * 16, 16), acNonZero);
                    leftYNonZero[by] = acNonZero ? (byte)1 : (byte)0;
                    aboveYNonZero[mbColumn * 4 + bx] = leftYNonZero[by];

                    // 重建：AC 反量化、DC 取逆 WHT 结果、IDCT、加预测、钳位写回平面。
                    block[0] = dcRecon[b];
                    for (var i = 1; i < 16; i++)
                    {
                        block[i] = yCoeffs[b * 16 + i] * dequant[3];
                    }

                    Vp8Decoder.InverseDct(block, recon);
                    for (var row = 0; row < 4; row++)
                    {
                        for (var col = 0; col < 4; col++)
                        {
                            var px = bx * 4 + col;
                            var py = by * 4 + row;
                            y[(y0 + py + 1) * yStride + x0 + px + 1] =
                                Clamp(prediction[py * 16 + px] + recon[row * 4 + col]);
                        }
                    }
                }

                // ---- 色度：8×8 DC 预测 → 4 个 4×4 DCT ----
                for (var plane = 0; plane < 2; plane++)
                {
                    var planeData = plane == 0 ? u : v;
                    var above = plane == 0 ? aboveUNonZero : aboveVNonZero;
                    var left = plane == 0 ? leftUNonZero : leftVNonZero;
                    var cx0 = mbColumn * 8;
                    var cy0 = mbRow * 8;

                    PredictDc8(planeData, uvStride, cx0, cy0, chromaPrediction);
                    GatherChromaResidual(planeData, uvStride, cx0, cy0, chromaPrediction, chromaResidual);

                    for (var j = 0; j < 4; j++)
                    {
                        var bx = j & 1;
                        var by = j >> 1;
                        for (var row = 0; row < 4; row++)
                        {
                            for (var col = 0; col < 4; col++)
                            {
                                var px = bx * 4 + col;
                                var py = by * 4 + row;
                                block[row * 4 + col] = chromaResidual[py * 8 + px];
                            }
                        }

                        ForwardDct4x4(block, block);
                        for (var i = 0; i < 16; i++)
                        {
                            block[i] = Quantize(block[i], i == 0 ? dequant[4] : dequant[5]);
                        }

                        var context = left[by] + above[mbColumn * 2 + bx];
                        var nonZero = HasNonZero(block);
                        WriteBlock(tokens, plane: 2, firstCoefficient: 0, context, block, nonZero);
                        left[by] = nonZero ? (byte)1 : (byte)0;
                        above[mbColumn * 2 + bx] = left[by];

                        for (var i = 0; i < 16; i++)
                        {
                            block[i] *= i == 0 ? dequant[4] : dequant[5];
                        }

                        Vp8Decoder.InverseDct(block, recon);
                        for (var row = 0; row < 4; row++)
                        {
                            for (var col = 0; col < 4; col++)
                            {
                                var px = bx * 4 + col;
                                var py = by * 4 + row;
                                planeData[(cy0 + py + 1) * uvStride + cx0 + px + 1] =
                                    Clamp(chromaPrediction[py * 8 + px] + recon[row * 4 + col]);
                            }
                        }
                    }
                }
            }
        }

        var headerLength = header.Flush();
        var tokenLength = tokens.Flush();
        if (header.Overflowed || tokens.Overflowed)
        {
            // 内部预算不足（理论不发生：768 B/宏块 > 最坏 550 B）：产物不完整，不得悄悄截断后继续写容器。
            written = output.Length;
            error = EncodeError.DestinationTooSmall;
            return false;
        }

        var total = 10 + headerLength + tokenLength;
        if (output.Length < total)
        {
            written = total;
            error = EncodeError.DestinationTooSmall;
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
        headerBytes.AsSpan(0, headerLength).CopyTo(output[10..]);
        tokenBytes.AsSpan(0, tokenLength).CopyTo(output[(10 + headerLength)..]);

        written = total;
        error = EncodeError.None;
        return true;
    }

    // 调用方（WebpLossyEncodeOptions.Quality）已在 init 校验 0..100，入口校验兜住直接调用。
    private static int QualityToQuantizer(int quality) => Math.Clamp(127 - quality * 123 / 100, 4, 127);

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

    private static void WriteHeader(Vp8RangeEncoder header, int quantizer)
    {
        header.WriteBit(128, 0); // color_space
        header.WriteBit(128, 0); // clamping_type
        header.WriteBit(128, 0); // segmentation_enabled
        header.WriteBit(128, 0); // simple_filter
        header.WriteLiteral(6, 0); // filter_level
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
        for (var i = 0; i < 4 * 8 * 3 * 11; i++)
        {
            header.WriteBit(Vp8Tables.CoeffUpdateProbs[i], 0);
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

}
