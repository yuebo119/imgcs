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
        // 分段量化（RFC 6386 第 10 节）：按亮度宏块方差二分，低方差段用更粗的基础量化器。
        ComputeSegments(
            y, yStride, mbColumns, mbRows, quantizer, segmentDelta, dequantBase,
            out var mbSegment, out var dequantBySegment, out var segmentProbs);

        var aboveYNonZero = new byte[mbColumns * 4];
        var leftYNonZero = new byte[4];
        var aboveUNonZero = new byte[mbColumns * 2];
        var leftUNonZero = new byte[2];
        var aboveVNonZero = new byte[mbColumns * 2];
        var leftVNonZero = new byte[2];
        var aboveY2NonZero = new byte[mbColumns];
        byte leftY2NonZero = 0;

        var block = new int[16];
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
                var bestI16J = TrialLumaI16(
                    rd, y, yStride, x0, y0, dequant, lambda, aboveI16, leftYNonZero, i16Y2Context);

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
                TrialLumaBPred(
                    rd, y, yStride, x0, y0, mbColumn, dequant, lambda, bpTopRight,
                    aboveYNonZero, leftYNonZero, bpModes, aboveBModes, leftBModes,
                    bpLeftNonZero, bpAboveNonZero, block, candidateCoeffs, recon, prediction4,
                    out var bpRate, out var bpSsd);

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

        if (!WriteFrame(
                output, width, height, headerLength, tokenLength,
                headerBytes.AsSpan(0, headerLength), tokenBytes.AsSpan(0, tokenLength), out var total))
        {
            written = total;
            error = EncodeError.DestinationTooSmall;
            return false;
        }

        written = total;
        error = EncodeError.None;
        return true;
    }
}
