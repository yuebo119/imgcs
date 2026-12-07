// 单遍 VP8 关键帧编码：模式决策、重建、token 写出。两遍调用时第一遍收集概率统计，
// 第二遍用更新后的系数概率表输出（RFC 6386 §13.4）。
using ImgCs.Primitives.Memory;

namespace ImgCs.Codecs.Webp.Vp8;

internal static partial class Vp8Encoder
{
    private static bool EncodePass(
        ReadOnlySpan<byte> rgba,
        int width,
        int height,
        int stride,
        int quantizer,
        byte[] coeffProbs,
        Vp8TokenStats? stats,
        byte[] headerBytes,
        byte[] tokenBytes,
        out int headerLength,
        out int tokenLength,
        out EncodeError error)
    {
        headerLength = 0;
        tokenLength = 0;
        error = EncodeError.None;

        var mbColumns = (width + 15) >> 4;
        var mbRows = (height + 15) >> 4;
        var mbCount = mbColumns * mbRows;
        var yStride = mbColumns * 16 + 2;
        var yHeight = mbRows * 16;
        var uvStride = mbColumns * 8 + 2;
        var uvHeight = mbRows * 8;

        using var yOwner = new PooledBuffer((yHeight + 2) * yStride);
        using var uOwner = new PooledBuffer((uvHeight + 2) * uvStride);
        using var vOwner = new PooledBuffer((uvHeight + 2) * uvStride);
        var y = yOwner.View;
        var u = uOwner.View;
        var v = vOwner.View;
        ClearPlanes(y, yStride, yHeight, u, v, uvStride, uvHeight);
        ConvertToYCbCr(rgba, width, height, stride, y, yStride, u, v, uvStride, mbColumns, mbRows);

        const int segmentDelta = 8;
        var header = new Vp8RangeEncoder(headerBytes, 0);
        var tokens = new Vp8RangeEncoder(tokenBytes, 0);
        WriteHeader(header, quantizer, segmentDelta, coeffProbs);

        var dequantBase = ConfigureDequant(quantizer);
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
                TrialLumaBPred(
                    rd, y, yStride, x0, y0, mbColumn, dequant, lambda, bpTopRight,
                    aboveYNonZero, leftYNonZero, bpModes, aboveBModes, leftBModes,
                    bpLeftNonZero, bpAboveNonZero, block, candidateCoeffs, recon, prediction4,
                    out var bpRate, out var bpSsd);

                // ---- 3. 决策与写出：两条路径的预测像素已定，只差 token 与上下文写回 ----
                if (bestI16J <= bpSsd + (lambda * bpRate))
                {
                    header.WriteTree(Vp8Tables.KfYModeTree, Vp8Tables.KfYModeProb, rd.I16Mode);
                    var i16BMode = rd.I16Mode switch { 0 => 0, 1 => 2, 2 => 3, _ => 1 };
                    for (var i = 0; i < 4; i++)
                    {
                        leftBModes[i] = (byte)i16BMode;
                        aboveBModes[mbColumn * 4 + i] = (byte)i16BMode;
                    }

                    var y2NonZero = HasNonZero(rd.I16Y2);
                    WriteBlock(tokens, plane: 1, firstCoefficient: 0, i16Y2Context, rd.I16Y2, y2NonZero, coeffProbs, stats);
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
                        WriteBlock(tokens, plane: 0, firstCoefficient: 1, acContext, rd.I16Coeffs.AsSpan(b * 16, 16), acNonZero, coeffProbs, stats);
                        leftYNonZero[by] = acNonZero ? (byte)1 : (byte)0;
                        aboveYNonZero[mbColumn * 4 + bx] = leftYNonZero[by];
                    }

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
                        WriteBlock(tokens, plane: 3, firstCoefficient: 0, acContext, coefficients, acNonZero, coeffProbs, stats);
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
                        WriteBlock(tokens, plane: 2, firstCoefficient: 0, context, coefficients, nonZero, coeffProbs, stats);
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

        if (stats is null && CaptureReconstruction is { } captureY)
        {
            var planeLength = (yHeight + 2) * yStride;
            y[..Math.Min(captureY.Length, planeLength)].CopyTo(captureY);
        }

        headerLength = header.Flush();
        tokenLength = tokens.Flush();
        if (header.Overflowed || tokens.Overflowed)
        {
            error = EncodeError.DestinationTooSmall;
            return false;
        }

        return true;
    }
}
