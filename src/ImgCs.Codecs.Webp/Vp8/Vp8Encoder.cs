using ImgCs.Primitives.Memory;

namespace ImgCs.Codecs.Webp.Vp8;

/// <summary>
/// 最小 VP8 key-frame 编码器：全部宏块 I16（DC）预测、色度 DC 预测、单 token 分区、
/// 单一基础量化器、不写环路滤波。每个宏块编码后立即用解码侧同一条反量化与逆变换
/// 重建到平面，后续宏块的预测基于重建像素，与 <c>Vp8Decoder</c> 严格对偶。
/// 范围与限制见 ADR-015。
/// </summary>
internal static class Vp8Encoder
{
    private static readonly byte[] Scan = [0, 1, 4, 8, 5, 2, 3, 6, 9, 12, 13, 10, 7, 11, 14, 15];

    public static bool TryEncode(
        ReadOnlySpan<byte> rgba,
        int width,
        int height,
        int stride,
        int quality,
        byte[] output,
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

        var yBuffer = BufferPool.Rent((yHeight + 2) * yStride);
        var uBuffer = BufferPool.Rent((uvHeight + 2) * uvStride);
        var vBuffer = BufferPool.Rent((uvHeight + 2) * uvStride);
        var headerBytes = new byte[4096];
        var tokenBytes = new byte[mbCount * 256 + 16384];
        try
        {
            var y = yBuffer.AsSpan(0, (yHeight + 2) * yStride);
            var u = uBuffer.AsSpan(0, (uvHeight + 2) * uvStride);
            var v = vBuffer.AsSpan(0, (uvHeight + 2) * uvStride);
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

            for (var mbRow = 0; mbRow < mbRows; mbRow++)
            {
                leftYNonZero.AsSpan().Clear();
                leftUNonZero.AsSpan().Clear();
                leftVNonZero.AsSpan().Clear();
                leftY2NonZero = 0;
                for (var mbColumn = 0; mbColumn < mbColumns; mbColumn++)
                {
                    var x0 = mbColumn * 16;
                    var y0 = mbRow * 16;

                    // 宏块头：无分段、无 skip 标志（mb_no_skip_coeff=0），Y 与 UV 均为 DC_PRED。
                    header.WriteTree(Vp8Tables.KfYModeTree, Vp8Tables.KfYModeProb, 0);
                    header.WriteTree(Vp8Tables.UvModeTree, Vp8Tables.KfUvModeProb, 0);

                    // ---- 亮度：16×16 DC 预测 → 16 个 4×4 DCT → WHT ----
                    PredictDc16(y, yStride, x0, y0, prediction);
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
            var total = 10 + headerLength + tokenLength;
            if (output.Length < total)
            {
                written = total;
                error = EncodeError.BufferTooSmall;
                return false;
            }

            var tag = headerLength << 5;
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
            headerBytes.AsSpan(0, headerLength).CopyTo(output.AsSpan(10));
            tokenBytes.AsSpan(0, tokenLength).CopyTo(output.AsSpan(10 + headerLength));

            written = total;
            error = EncodeError.None;
            return true;
        }
        finally
        {
            BufferPool.Return(yBuffer);
            BufferPool.Return(uBuffer);
            BufferPool.Return(vBuffer);
        }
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

    private static byte Clamp(int value) => (byte)(value < 0 ? 0 : value > 255 ? 255 : value);

    /// <summary>16×16 DC 预测，与解码器 Predict16 的 mode 0 分支逐式一致。</summary>
    private static void PredictDc16(Span<byte> y, int stride, int x0, int y0, Span<byte> prediction)
    {
        var sum = 0;
        if (y0 > 0)
        {
            for (var i = 0; i < 16; i++) sum += y[y0 * stride + x0 + i + 1];
        }

        if (x0 > 0)
        {
            for (var i = 0; i < 16; i++) sum += y[(y0 + i + 1) * stride + x0];
        }

        int dc;
        if (y0 > 0 && x0 > 0) dc = (sum + 16) >> 5;
        else if (y0 > 0 || x0 > 0) dc = (sum + 8) >> 4;
        else dc = 128;
        prediction.Fill((byte)dc);
    }

    /// <summary>8×8 DC 预测，与解码器 Predict8 的 mode 0 分支逐式一致。</summary>
    private static void PredictDc8(Span<byte> plane, int stride, int x0, int y0, Span<byte> prediction)
    {
        var sum = 0;
        if (y0 > 0)
        {
            for (var i = 0; i < 8; i++) sum += plane[y0 * stride + x0 + i + 1];
        }

        if (x0 > 0)
        {
            for (var i = 0; i < 8; i++) sum += plane[(y0 + i + 1) * stride + x0];
        }

        int dc;
        if (y0 > 0 && x0 > 0) dc = (sum + 8) >> 4;
        else if (y0 > 0 || x0 > 0) dc = (sum + 4) >> 3;
        else dc = 128;
        prediction.Fill((byte)dc);
    }

    private static void GatherResidual(Span<byte> y, int stride, int x0, int y0, ReadOnlySpan<byte> prediction, Span<int> residual)
    {
        for (var py = 0; py < 16; py++)
        {
            for (var px = 0; px < 16; px++)
            {
                residual[py * 16 + px] = y[(y0 + py + 1) * stride + x0 + px + 1] - prediction[py * 16 + px];
            }
        }
    }

    private static void GatherChromaResidual(Span<byte> plane, int stride, int x0, int y0, ReadOnlySpan<byte> prediction, Span<int> residual)
    {
        for (var py = 0; py < 8; py++)
        {
            for (var px = 0; px < 8; px++)
            {
                residual[py * 8 + px] = plane[(y0 + py + 1) * stride + x0 + px + 1] - prediction[py * 8 + px];
            }
        }
    }

    /// <summary>16 个 4×4 DCT 取 DC 组成 4×4 阵列，再做 WHT 得到 Y2 系数（未量化）。</summary>
    private static void TransformY(ReadOnlySpan<int> residual, Span<int> yCoeffs, Span<int> y2)
    {
        Span<int> block = stackalloc int[16];
        Span<int> dc = stackalloc int[16];
        for (var b = 0; b < 16; b++)
        {
            var bx = (b & 3) * 4;
            var by = (b >> 2) * 4;
            for (var py = 0; py < 4; py++)
            {
                for (var px = 0; px < 4; px++)
                {
                    block[py * 4 + px] = residual[(by + py) * 16 + bx + px];
                }
            }

            ForwardDct4x4(block, block);
            dc[b] = block[0];
            yCoeffs[b * 16] = 0;
            for (var i = 1; i < 16; i++)
            {
                yCoeffs[b * 16 + i] = block[i];
            }
        }

        ForwardWht(dc, y2);
    }

    private static int Quantize(int value, int factor)
    {
        if (factor <= 0) return value;
        return value >= 0 ? (value + factor / 2) / factor : (value - factor / 2) / factor;
    }

    /// <summary>
    /// 4×4 正向 DCT：用解码器 <c>InverseDct</c> 变换矩阵 M 的转置做两趟，最后整体除 2。
    /// 逆变换为 (1/8)·M·X·Mᵀ 且 M·Mᵀ = 4I，故正向 0.5·Mᵀ·x·M，二维 DC 增益 8。
    /// Mᵀ 的四个行系数（×4096）：[1,1,1,1]、[1.3066,0.5412,-0.5412,-1.3066]、
    /// [1,-1,-1,1]、[0.5412,-1.3066,1.3066,-0.5412]。
    /// </summary>
    internal static void ForwardDct4x4(ReadOnlySpan<int> input, Span<int> output)
    {
        Span<int> temp = stackalloc int[16];
        for (var i = 0; i < 4; i++)
        {
            var x0 = input[i * 4];
            var x1 = input[i * 4 + 1];
            var x2 = input[i * 4 + 2];
            var x3 = input[i * 4 + 3];
            temp[i * 4] = (4096 * (x0 + x1 + x2 + x3) + 2048) >> 12;
            temp[i * 4 + 1] = (5352 * x0 + 2217 * x1 - 2217 * x2 - 5352 * x3 + 2048) >> 12;
            temp[i * 4 + 2] = (4096 * (x0 - x1 - x2 + x3) + 2048) >> 12;
            temp[i * 4 + 3] = (2217 * x0 - 5352 * x1 + 5352 * x2 - 2217 * x3 + 2048) >> 12;
        }

        for (var i = 0; i < 4; i++)
        {
            var x0 = temp[i];
            var x1 = temp[4 + i];
            var x2 = temp[8 + i];
            var x3 = temp[12 + i];
            var t0 = (4096 * (x0 + x1 + x2 + x3) + 2048) >> 12;
            var t1 = (5352 * x0 + 2217 * x1 - 2217 * x2 - 5352 * x3 + 2048) >> 12;
            var t2 = (4096 * (x0 - x1 - x2 + x3) + 2048) >> 12;
            var t3 = (2217 * x0 - 5352 * x1 + 5352 * x2 - 2217 * x3 + 2048) >> 12;
            output[i] = (t0 + 1) >> 1;
            output[4 + i] = (t1 + 1) >> 1;
            output[8 + i] = (t2 + 1) >> 1;
            output[12 + i] = (t3 + 1) >> 1;
        }
    }

    /// <summary>
    /// 4×4 正向 WHT：两趟无位移蝶形后整体除 2。解码器 <c>InverseWht</c> 对均匀输入 u 输出 2u
    /// （二维增益 2），故正向需给 8u（=16u/2），两趟无位移蝶形对均匀输入给 16u。
    /// </summary>
    internal static void ForwardWht(ReadOnlySpan<int> input, Span<int> output)
    {
        Span<int> temp = stackalloc int[16];
        for (var i = 0; i < 4; i++)
        {
            var a = input[i] + input[12 + i];
            var b = input[4 + i] + input[8 + i];
            var c = input[4 + i] - input[8 + i];
            var d = input[i] - input[12 + i];
            temp[i] = a + b;
            temp[4 + i] = c + d;
            temp[8 + i] = a - b;
            temp[12 + i] = d - c;
        }

        for (var i = 0; i < 4; i++)
        {
            var baseIndex = i * 4;
            var a = temp[baseIndex] + temp[baseIndex + 3];
            var b = temp[baseIndex + 1] + temp[baseIndex + 2];
            var c = temp[baseIndex + 1] - temp[baseIndex + 2];
            var d = temp[baseIndex] - temp[baseIndex + 3];
            output[baseIndex] = (a + b + 1) >> 1;
            output[baseIndex + 1] = (c + d + 1) >> 1;
            output[baseIndex + 2] = (a - b + 1) >> 1;
            output[baseIndex + 3] = (d - c + 1) >> 1;
        }
    }

    private static bool HasNonZero(ReadOnlySpan<int> block)
    {
        for (var i = 0; i < block.Length; i++)
        {
            if (block[i] != 0) return true;
        }

        return false;
    }

    private static void WriteBlock(
        Vp8RangeEncoder tokens,
        int plane,
        int firstCoefficient,
        int context,
        ReadOnlySpan<int> block,
        bool hasNonZero)
    {
        if (!hasNonZero)
        {
            // 全零块：单个 EOB token，位置取首系数、沿用宏块上下文、EOB 分支可达。
            WriteTokenAt(tokens, plane, firstCoefficient, context, skipEob: false, 11);
            return;
        }

        var last = -1;
        for (var position = 15; position >= firstCoefficient; position--)
        {
            if (block[Scan[position]] != 0)
            {
                last = position;
                break;
            }
        }

        var previousWasZero = false;
        var tokenContext = context;
        for (var position = firstCoefficient; position <= last; position++)
        {
            var value = block[Scan[position]];
            var token = TokenFor(value);
            WriteTokenAt(tokens, plane, position, tokenContext, previousWasZero, token);
            if (token != 0)
            {
                WriteMagnitude(tokens, token, Math.Abs(value));
                tokens.WriteBit(128, value < 0 ? 1 : 0);
            }

            tokenContext = Math.Min(Math.Abs(value), 2);
            previousWasZero = value == 0;
        }

        // last 之后还有系数位时补 EOB；last==15 时循环已覆盖全部位置，无需 EOB。
        if (last < 15)
        {
            WriteTokenAt(tokens, plane, last + 1, tokenContext, previousWasZero, 11);
        }
    }

    private static int TokenFor(int value)
    {
        var magnitude = Math.Abs(value);
        return magnitude switch
        {
            0 => 0,
            1 => 1,
            2 => 2,
            3 => 3,
            4 => 4,
            <= 6 => 5,
            <= 10 => 6,
            <= 18 => 7,
            <= 34 => 8,
            <= 66 => 9,
            _ => 10,
        };
    }

    private static void WriteMagnitude(Vp8RangeEncoder tokens, int token, int magnitude)
    {
        switch (token)
        {
            case 5:
                tokens.WriteBit(Vp8Tables.Pcat1[0], (magnitude - 5) & 1);
                break;
            case 6:
                WriteExtra(tokens, Vp8Tables.Pcat2, magnitude - 7);
                break;
            case 7:
                WriteExtra(tokens, Vp8Tables.Pcat3, magnitude - 11);
                break;
            case 8:
                WriteExtra(tokens, Vp8Tables.Pcat4, magnitude - 19);
                break;
            case 9:
                WriteExtra(tokens, Vp8Tables.Pcat5, magnitude - 35);
                break;
            case 10:
                WriteExtra(tokens, Vp8Tables.Pcat6, magnitude - 67);
                break;
        }
    }

    /// <summary>
    /// 与解码器 ReadExtra 对偶：解码器从左到右累积 `value = value*2 + bit`，
    /// 故编码器先写最高位、使用 <c>probabilities[0]</c>。
    /// </summary>
    private static void WriteExtra(Vp8RangeEncoder tokens, ReadOnlySpan<byte> probabilities, int value)
    {
        var count = probabilities.Length;
        for (var i = 0; i < count; i++)
        {
            tokens.WriteBit(probabilities[i], (value >> (count - 1 - i)) & 1);
        }
    }

    /// <summary>
    /// 按 (plane, 位置→band, context) 定位概率行并写 token；
    /// <paramref name="skipEob"/> 为真时从树索引 2 起（前系数为零，EOB 分支不可达）。
    /// </summary>
    private static void WriteTokenAt(Vp8RangeEncoder tokens, int plane, int position, int context, bool skipEob, int token)
    {
        var band = Vp8Tables.CoeffBands[Math.Clamp(position, 0, 15)];
        var row = Vp8Tables.CoeffProbabilityIndex(plane, band, context);
        var probabilities = Vp8Tables.DefaultCoeffProbs.AsSpan(row, 11);
        tokens.WriteTree(Vp8Tables.CoeffTree, probabilities, token, skipEob ? 2 : 0);
    }
}
