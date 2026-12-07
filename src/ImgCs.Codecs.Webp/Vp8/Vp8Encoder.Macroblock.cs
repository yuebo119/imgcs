// Vp8Encoder 的宏块决策内核：I16 四模式试算与 B_PRED 逐块 RD 精选。
// 从 Vp8Encoder.cs 拆出（file-size 门禁 P-0），逻辑未变。
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;

namespace ImgCs.Codecs.Webp.Vp8;

internal static partial class Vp8Encoder
{
    /// <summary>
    /// I16 四模式试算：J = SSD + lambda * rate 取最小，结果写入 <paramref name="rd"/> 的
    /// I16Mode / I16Coeffs / I16Y2 / I16Recon，返回最优 J。
    /// </summary>
    private static long TrialLumaI16(
        RdWorkspace rd,
        Span<byte> y,
        int yStride,
        int x0,
        int y0,
        int[] dequant,
        long lambda,
        ReadOnlySpan<byte> aboveI16,
        ReadOnlySpan<byte> leftYNonZero,
        int i16Y2Context)
    {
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

        return bestI16J;
    }

    /// <summary>
    /// B_PRED 试算：逐块取 SAD 前三候选，按 J = SSD + lambda * rate 精选并立即重建到平面。
    /// 返回的 bpRate / bpSsd 用于与 I16 路径比较。
    /// </summary>
    private static void TrialLumaBPred(
        RdWorkspace rd,
        Span<byte> y,
        int yStride,
        int x0,
        int y0,
        int mbColumn,
        int[] dequant,
        long lambda,
        ReadOnlySpan<byte> bpTopRight,
        Span<byte> aboveYNonZero,
        Span<byte> leftYNonZero,
        Span<byte> bpModes,
        Span<byte> aboveBModes,
        Span<byte> leftBModes,
        byte[] bpLeftNonZero,
        byte[] bpAboveNonZero,
        Span<int> block,
        Span<int> candidateCoeffs,
        Span<int> recon,
        Span<byte> prediction4,
        out int bpRate,
        out long bpSsd)
    {
        bpRate = (int)Vp8RateModel.KfYModeCost[4];
        bpSsd = 0L;
        leftYNonZero[..4].CopyTo(bpLeftNonZero);
        aboveYNonZero.Slice(mbColumn * 4, 4).CopyTo(bpAboveNonZero);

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
                var sad = Sad4x4(y, yStride, px0, py0, prediction4);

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
                block[..16].CopyTo(candidateCoeffs);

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
    }

    /// <summary>
    /// 4×4 块的 16 像素绝对差和（B_PRED 十模式候选枚举的热点）。
    /// 四行各取一个 uint 拼成 16 字节：SSE2 用一条 psadbw 求两半的和，ARM64 用
    /// AbsoluteDifference + Widen 避免 byte 累加溢出，其余平台走标量回退。
    /// 2026-12-07 段探针：SAD 占 B_PRED 试算段 16%–40% 的耗时；向量化后 512×512 q75
    /// 端到端快 4.4%–9.5%，54 组矩阵产物与 PSNR 字段零差异。
    /// </summary>
    private static int Sad4x4(ReadOnlySpan<byte> y, int yStride, int px0, int py0, ReadOnlySpan<byte> prediction)
    {
        var baseIndex = ((py0 + 1) * yStride) + px0 + 1;
        if (Sse2.IsSupported)
        {
            var src = Vector128.Create(
                MemoryMarshal.Read<uint>(y.Slice(baseIndex, 4)),
                MemoryMarshal.Read<uint>(y.Slice(baseIndex + yStride, 4)),
                MemoryMarshal.Read<uint>(y.Slice(baseIndex + (yStride * 2), 4)),
                MemoryMarshal.Read<uint>(y.Slice(baseIndex + (yStride * 3), 4)));
            var pred = MemoryMarshal.Read<Vector128<byte>>(prediction);
            var sums = Sse2.SumAbsoluteDifferences(src.AsByte(), pred);
            return sums.GetElement(0) + sums.GetElement(4);
        }

        if (AdvSimd.IsSupported)
        {
            var src = Vector128.Create(
                MemoryMarshal.Read<uint>(y.Slice(baseIndex, 4)),
                MemoryMarshal.Read<uint>(y.Slice(baseIndex + yStride, 4)),
                MemoryMarshal.Read<uint>(y.Slice(baseIndex + (yStride * 2), 4)),
                MemoryMarshal.Read<uint>(y.Slice(baseIndex + (yStride * 3), 4)));
            var pred = MemoryMarshal.Read<Vector128<byte>>(prediction);
            var diff = AdvSimd.AbsoluteDifference(src.AsByte(), pred);
            var wide = Vector128.WidenLower(diff) + Vector128.WidenUpper(diff);
            return Vector128.Sum(wide);
        }

        var sad = 0;
        for (var row = 0; row < 4; row++)
        {
            for (var col = 0; col < 4; col++)
            {
                sad += Math.Abs(y[baseIndex + (row * yStride) + col] - prediction[(row * 4) + col]);
            }
        }

        return sad;
    }
}
