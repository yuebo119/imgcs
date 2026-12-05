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
    /// <summary>诊断：非 null 时在编码结束时拷出 Y 平面重建结果（校验编码器与解码器重建一致）。</summary>
    [ThreadStatic]
    internal static byte[]? CaptureReconstruction;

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

        const int segmentDelta = 8;
        var header = new Vp8RangeEncoder(headerBytes, 0);
        var tokens = new Vp8RangeEncoder(tokenBytes, 0);
        WriteHeader(header, quantizer, segmentDelta);

        var dequantBase = ConfigureDequant(quantizer);
        var aboveYNonZero = new byte[mbColumns * 4];
        var leftYNonZero = new byte[4];
        var aboveUNonZero = new byte[mbColumns * 2];
        var leftUNonZero = new byte[2];
        var aboveVNonZero = new byte[mbColumns * 2];
        var leftVNonZero = new byte[2];
        var aboveY2NonZero = new byte[mbColumns];
        byte leftY2NonZero = 0;

        var chromaPrediction = new byte[64];
        var chromaResidual = new int[64];
        var block = new int[16];
        var residual4 = new int[16];
        var candidateCoeffs = new int[16];
        var recon = new int[16];
        var prediction4 = new byte[16];
        var bpModes = new byte[16];
        var bpTopRight = new byte[4];
        var aboveBModes = new byte[mbColumns * 4];
        var leftBModes = new byte[4];
        var bpLeftNonZero = new byte[4];
        var bpAboveNonZero = new byte[4];
        var rd = new RdWorkspace();
        // ---- 分段量化（RFC 6386 第 10 节）----
        // 按亮度宏块方差二分：低方差段（背景、平坦区）用更粗的量化器，高方差段（纹理）保持基础
        // 量化器。量化矩阵本身不变（仍是规范写死的 6 个标量），只有 base_q 的整数偏移，因此不
        // 生成新表，不属于 C-07 排除的「按图像内容生成量化表」。
        var mbSegment = new byte[mbCount];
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
        for (var i = 0; i < mbCount; i++)
        {
            mbSegment[i] = variance[i] > medianVariance ? (byte)1 : (byte)0;
        }

        var dequantBySegment = new int[2][];
        dequantBySegment[0] = ConfigureDequant(Math.Clamp(quantizer + segmentDelta, 0, 127));
        dequantBySegment[1] = dequantBase;
        var segmentProbs = new byte[3];
        segmentProbs.AsSpan().Fill(128);

        // J = SSD + lambda * rate。lambda 取基础 AC 量化步长平方的 1/4（推导见 W3-1 记录）。
        var lambda = Math.Max(1, dequantBase[3] * dequantBase[3] / 4);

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
                var segment = mbSegment[(mbRow * mbColumns) + mbColumn];
                var dequant = dequantBySegment[segment];
                header.WriteTree(Vp8Tables.SegmentTree, segmentProbs, segment);

                // ---- 1. I16 四模式试算：J = SSD + lambda * rate 取最小 ----
                // 只按 SAD 比较时 B_PRED 恒胜：它每块独立选模式，SAD 总和不大于 I16 任一模式的
                // 全宏块 SAD（同一 V/H 预测在 4×4 粒度上只会更准）。但 B_PRED 要付 16 个独立
                // DC token 与 16 个模式位，行重复内容上远贵于 I16 的 Y2 汇总 + 16 个全零 AC 块。
                // 两者的重建几乎相同而码率差一个量级，只有把 rate 计入代价才能分辨。
                var aboveI16 = aboveYNonZero.AsSpan(mbColumn * 4, 4);
                var i16Y2Context = leftY2NonZero + aboveY2NonZero[mbColumn];
                var bestI16J = long.MaxValue;
                for (var mode = 0; mode < 4; mode++)
                {
                    var rate = TrialI16Mode(
                        rd, y, yStride, x0, y0, mode, dequant, aboveI16, leftYNonZero, i16Y2Context, out var ssd);
                    var candidate = ssd + (lambda * rate);
                    if (candidate >= bestI16J)
                    {
                        continue;
                    }

                    bestI16J = candidate;
                    rd.I16Mode = mode;
                    rd.Coeffs.AsSpan(0, 256).CopyTo(rd.I16Coeffs);
                    rd.Y2Quantized.AsSpan(0, 16).CopyTo(rd.I16Y2);
                    rd.ReconOut.AsSpan(0, 256).CopyTo(rd.I16Recon);
                }

                for (var i = 0; i < 4; i++)
                {
                    if (y0 == 0) bpTopRight[i] = 127;
                    else if (mbColumn == mbColumns - 1) bpTopRight[i] = y[y0 * yStride + x0 + 16];
                    else bpTopRight[i] = y[y0 * yStride + x0 + 16 + i + 1];
                }

                // ---- 2. B_PRED 试算：逐块取 SAD 前三候选，按 J = SSD + lambda * rate 精选 ----
                // 只按 SAD 选模式会让「预测更准但系数更贵」的模式胜出，例如周期纹理上 SAD 最优的
                // 方向模式往往要把残差拆成更多非零系数。RD 把模式位与系数位一并计入代价。
                // 逐块进行而非先全 SAD：块 b 的预测依赖上方与左方块的当前重建结果。
                var bpRate = (int)Vp8RateModel.KfYModeCost[4];
                var bpSsd = 0L;
                leftYNonZero.AsSpan(0, 4).CopyTo(bpLeftNonZero);
                aboveYNonZero.AsSpan(mbColumn * 4, 4).CopyTo(bpAboveNonZero);

                for (var b = 0; b < 16; b++)
                {
                    var bx = b & 3;
                    var by = b >> 2;
                    var px0 = x0 + bx * 4;
                    var py0 = y0 + by * 4;

                    var sad1 = int.MaxValue;
                    var sad2 = int.MaxValue;
                    var sad3 = int.MaxValue;
                    byte mode1 = 0;
                    byte mode2 = 0;
                    byte mode3 = 0;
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

                        if (sad < sad1)
                        {
                            sad3 = sad2;
                            mode3 = mode2;
                            sad2 = sad1;
                            mode2 = mode1;
                            sad1 = sad;
                            mode1 = (byte)mode;
                        }
                        else if (sad < sad2)
                        {
                            sad3 = sad2;
                            mode3 = mode2;
                            sad2 = sad;
                            mode2 = (byte)mode;
                        }
                        else if (sad < sad3)
                        {
                            sad3 = sad;
                            mode3 = (byte)mode;
                        }
                    }

                    var aboveMode = b >= 4 ? bpModes[b - 4] : aboveBModes[mbColumn * 4 + bx];
                    var leftMode = b % 4 == 0 ? leftBModes[b >> 2] : bpModes[b - 1];
                    var modeContext = ((aboveMode * 10) + leftMode) * 10;
                    var acContext = bpLeftNonZero[by] + bpAboveNonZero[bx];

                    var bestJ = long.MaxValue;
                    var bestSsd = 0L;
                    var bestBits = 0;
                    var bestNonZero = false;
                    var chosenMode = mode1;
                    for (var candidate = 0; candidate < 3; candidate++)
                    {
                        var mode = candidate == 0 ? mode1 : (candidate == 1 ? mode2 : mode3);
                        Vp8Prediction.Predict4(y, yStride, px0, py0, mode, bpTopRight, prediction4);
                        for (var row = 0; row < 4; row++)
                        {
                            for (var col = 0; col < 4; col++)
                            {
                                block[(row * 4) + col] =
                                    y[(py0 + row + 1) * yStride + px0 + col + 1] - prediction4[(row * 4) + col];
                            }
                        }

                        ForwardDct4x4(block, block);
                        for (var k = 0; k < 16; k++)
                        {
                            block[k] = Quantize(block[k], k == 0 ? dequant[2] : dequant[3]);
                        }

                        var nonZero = HasNonZero(block);
                        var bits = EstimateBlockBits(3, 0, acContext, block, nonZero)
                            + Vp8RateModel.BModeCost[modeContext + mode];
                        block.AsSpan(0, 16).CopyTo(candidateCoeffs);

                        for (var k = 0; k < 16; k++)
                        {
                            block[k] *= k == 0 ? dequant[2] : dequant[3];
                        }

                        Vp8Decoder.InverseDct(block, recon);
                        var ssd = 0L;
                        for (var row = 0; row < 4; row++)
                        {
                            for (var col = 0; col < 4; col++)
                            {
                                var value = Clamp(prediction4[(row * 4) + col] + recon[(row * 4) + col]);
                                var d = y[(py0 + row + 1) * yStride + px0 + col + 1] - value;
                                ssd += d * d;
                            }
                        }

                        var cost = ssd + (lambda * bits);
                        if (cost < bestJ)
                        {
                            bestJ = cost;
                            bestSsd = ssd;
                            bestBits = bits;
                            bestNonZero = nonZero;
                            chosenMode = (byte)mode;
                            candidateCoeffs.CopyTo(rd.BpCoeffs.AsSpan(b * 16, 16));
                        }
                    }

                    // 用选中模式重建本块，供下一块的预测使用。
                    Vp8Prediction.Predict4(y, yStride, px0, py0, chosenMode, bpTopRight, prediction4);
                    for (var k = 0; k < 16; k++)
                    {
                        block[k] = rd.BpCoeffs[(b * 16) + k] * (k == 0 ? dequant[2] : dequant[3]);
                    }

                    Vp8Decoder.InverseDct(block, recon);
                    for (var row = 0; row < 4; row++)
                    {
                        for (var col = 0; col < 4; col++)
                        {
                            y[(py0 + row + 1) * yStride + px0 + col + 1] =
                                Clamp(prediction4[(row * 4) + col] + recon[(row * 4) + col]);
                        }
                    }

                    bpModes[b] = chosenMode;
                    bpRate += bestBits;
                    bpSsd += bestSsd;
                    bpLeftNonZero[by] = bestNonZero ? (byte)1 : (byte)0;
                    bpAboveNonZero[bx] = bpLeftNonZero[by];
                }

                // ---- 3. 决策与写出：两条路径的预测像素已定，只差 token 与上下文写回 ----
                if (bestI16J <= bpSsd + (lambda * bpRate))
                {
                    header.WriteTree(Vp8Tables.KfYModeTree, Vp8Tables.KfYModeProb, rd.I16Mode);
                    // I16 的 16 个子块模式上下文按解码器映射填（yMode 0→B_DC、1→B_TM、2→B_VE、3→B_HE），
                    // 填错会让下一个宏块的 B 模式概率行错位，表现为重建严重偏移。
                    var i16BMode = rd.I16Mode switch { 0 => 0, 1 => 2, 2 => 3, _ => 1 };
                    for (var i = 0; i < 4; i++)
                    {
                        leftBModes[i] = (byte)i16BMode;
                        aboveBModes[mbColumn * 4 + i] = (byte)i16BMode;
                    }

                    var y2NonZero = HasNonZero(rd.I16Y2);
                    WriteBlock(tokens, plane: 1, firstCoefficient: 0, i16Y2Context, rd.I16Y2, y2NonZero);
                    leftY2NonZero = y2NonZero ? (byte)1 : (byte)0;
                    aboveY2NonZero[mbColumn] = leftY2NonZero;

                    for (var b = 0; b < 16; b++)
                    {
                        var bx = b & 3;
                        var by = b >> 2;
                        var acNonZero = false;
                        for (var i = 1; i < 16; i++)
                        {
                            if (rd.I16Coeffs[(b * 16) + i] != 0)
                            {
                                acNonZero = true;
                                break;
                            }
                        }

                        var acContext = leftYNonZero[by] + aboveYNonZero[mbColumn * 4 + bx];
                        WriteBlock(tokens, plane: 0, firstCoefficient: 1, acContext, rd.I16Coeffs.AsSpan(b * 16, 16), acNonZero);
                        leftYNonZero[by] = acNonZero ? (byte)1 : (byte)0;
                        aboveYNonZero[mbColumn * 4 + bx] = leftYNonZero[by];
                    }

                    // B_PRED 试算已把平面写成自身的重建；I16 胜出时用缓存重建覆盖回来。
                    for (var py = 0; py < 16; py++)
                    {
                        for (var px = 0; px < 16; px++)
                        {
                            y[((y0 + py + 1) * yStride) + x0 + px + 1] = rd.I16Recon[(py * 16) + px];
                        }
                    }
                }
                else
                {
                    header.WriteTree(Vp8Tables.KfYModeTree, Vp8Tables.KfYModeProb, 4);
                    for (var b = 0; b < 16; b++)
                    {
                        var aboveMode = b >= 4 ? bpModes[b - 4] : aboveBModes[mbColumn * 4 + (b & 3)];
                        var leftMode = b % 4 == 0 ? leftBModes[b >> 2] : bpModes[b - 1];
                        header.WriteTree(Vp8Tables.BModeTree, Vp8Tables.KfBModeProb.AsSpan((aboveMode * 10 + leftMode) * 9, 9), bpModes[b]);
                    }

                    for (var b = 0; b < 16; b++)
                    {
                        var bx = b & 3;
                        var by = b >> 2;
                        var coefficients = rd.BpCoeffs.AsSpan(b * 16, 16);
                        var acNonZero = HasNonZero(coefficients);
                        var acContext = leftYNonZero[by] + aboveYNonZero[mbColumn * 4 + bx];
                        WriteBlock(tokens, plane: 3, firstCoefficient: 0, acContext, coefficients, acNonZero);
                        leftYNonZero[by] = acNonZero ? (byte)1 : (byte)0;
                        aboveYNonZero[mbColumn * 4 + bx] = leftYNonZero[by];
                    }

                    for (var b = 0; b < 16; b++)
                    {
                        aboveBModes[mbColumn * 4 + (b & 3)] = bpModes[b];
                        leftBModes[b >> 2] = bpModes[b];
                    }
                }

                // ---- 4. 色度：三模式联合 RD（VP8 每宏块只有一个 uv_mode，U/V 共用） ----
                var bestChromaSum = long.MaxValue;
                var bestChromaMode = 0;
                for (var mode = 0; mode < 3; mode++)
                {
                    var rateU = TrialChromaMode(
                        rd, u, uvStride, mbColumn * 8, mbRow * 8, mode, dequant,
                        aboveUNonZero.AsSpan(mbColumn * 2, 2), leftUNonZero, out var ssdU);
                    var rateV = TrialChromaMode(
                        rd, v, uvStride, mbColumn * 8, mbRow * 8, mode, dequant,
                        aboveVNonZero.AsSpan(mbColumn * 2, 2), leftVNonZero, out var ssdV);
                    var chromaCost = ssdU + ssdV + (lambda * (rateU + rateV));
                    if (chromaCost < bestChromaSum)
                    {
                        bestChromaSum = chromaCost;
                        bestChromaMode = mode;
                    }
                }

                // 用选中的模式重算一次，取两侧的量化系数与重建像素。
                TrialChromaMode(
                    rd, u, uvStride, mbColumn * 8, mbRow * 8, bestChromaMode, dequant,
                    aboveUNonZero.AsSpan(mbColumn * 2, 2), leftUNonZero, out _);
                rd.ChromaCoeffs.AsSpan(0, 64).CopyTo(rd.ChromaBestCoeffs0);
                rd.ChromaRecon.AsSpan(0, 64).CopyTo(rd.ChromaBestRecon0);
                TrialChromaMode(
                    rd, v, uvStride, mbColumn * 8, mbRow * 8, bestChromaMode, dequant,
                    aboveVNonZero.AsSpan(mbColumn * 2, 2), leftVNonZero, out _);
                rd.ChromaCoeffs.AsSpan(0, 64).CopyTo(rd.ChromaBestCoeffs1);
                rd.ChromaRecon.AsSpan(0, 64).CopyTo(rd.ChromaBestRecon1);

                header.WriteTree(Vp8Tables.UvModeTree, Vp8Tables.KfUvModeProb, bestChromaMode);

                for (var chromaPlane = 0; chromaPlane < 2; chromaPlane++)
                {
                    var planeData = chromaPlane == 0 ? u : v;
                    var aboveNonZero = chromaPlane == 0 ? aboveUNonZero : aboveVNonZero;
                    var leftNonZero = chromaPlane == 0 ? leftUNonZero : leftVNonZero;
                    var cx0 = mbColumn * 8;
                    var cy0 = mbRow * 8;
                    var bestCoeffs = chromaPlane == 0 ? rd.ChromaBestCoeffs0 : rd.ChromaBestCoeffs1;
                    var bestRecon = chromaPlane == 0 ? rd.ChromaBestRecon0 : rd.ChromaBestRecon1;

                    for (var j = 0; j < 4; j++)
                    {
                        var bx = j & 1;
                        var by = j >> 1;
                        var coefficients = bestCoeffs.AsSpan(j * 16, 16);
                        var nonZero = HasNonZero(coefficients);
                        var context = leftNonZero[by] + aboveNonZero[mbColumn * 2 + bx];
                        WriteBlock(tokens, plane: 2, firstCoefficient: 0, context, coefficients, nonZero);
                        leftNonZero[by] = nonZero ? (byte)1 : (byte)0;
                        aboveNonZero[mbColumn * 2 + bx] = leftNonZero[by];
                    }

                    for (var py = 0; py < 8; py++)
                    {
                        for (var px = 0; px < 8; px++)
                        {
                            planeData[((cy0 + py + 1) * uvStride) + cx0 + px + 1] = bestRecon[(py * 8) + px];
                        }
                    }
                }
            }
        }

        if (CaptureReconstruction is { } captureY)
        {
            var planeLength = (yHeight + 2) * yStride;
            y[..Math.Min(captureY.Length, planeLength)].CopyTo(captureY);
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

    private static void WriteHeader(Vp8RangeEncoder header, int quantizer, int segmentDelta)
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
