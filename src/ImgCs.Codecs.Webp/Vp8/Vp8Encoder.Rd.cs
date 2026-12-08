// VP8 编码的率失真（RD）决策分片：块位成本估计与 I16 候选试算。
// 位成本表见 Vp8RateModel；代价函数 J = SSD + lambda * rate，lambda 由 AC 量化步长推导
// （见 Vp8Encoder 主循环内的推导注释）。所有试算只读平面与上下文数组，
// 决策落地前不改动解码侧可见状态。
namespace ImgCs.Codecs.Webp.Vp8;

internal static partial class Vp8Encoder
{
    /// <summary>RD 试算缓冲与候选结果；每帧分配一次，逐宏块复用。</summary>
    private sealed class RdWorkspace
    {
        public readonly byte[] Prediction = new byte[256];
        public readonly int[] Residual = new int[256];
        public readonly int[] Coeffs = new int[256];
        public readonly int[] Y2 = new int[16];
        public readonly int[] Y2Quantized = new int[16];
        public readonly int[] Y2Dequantized = new int[16];
        public readonly int[] DcRecon = new int[16];
        public readonly int[] Recon = new int[16];
        public readonly int[] Block = new int[16];
        public readonly byte[] ReconOut = new byte[256];

        public int I16Mode;
        public readonly int[] I16Coeffs = new int[256];
        public readonly int[] I16Y2 = new int[16];
        public readonly byte[] I16Recon = new byte[256];

        public readonly int[] BpCoeffs = new int[256];

        public readonly byte[] ChromaPrediction = new byte[64];
        public readonly int[] ChromaResidual = new int[64];
        public readonly int[] ChromaCoeffs = new int[64];
        public readonly byte[] ChromaRecon = new byte[64];
        public readonly int[] ChromaBestCoeffs0 = new int[64];
        public readonly int[] ChromaBestCoeffs1 = new int[64];
        public readonly byte[] ChromaBestRecon0 = new byte[64];
        public readonly byte[] ChromaBestRecon1 = new byte[64];

        // 当前候选模式的 U/V 结果：模式循环内直接缓存，避免选中后重跑两次 TrialChromaMode。
        public readonly int[] ChromaTrialCoeffs0 = new int[64];
        public readonly int[] ChromaTrialCoeffs1 = new int[64];
        public readonly byte[] ChromaTrialRecon0 = new byte[64];
        public readonly byte[] ChromaTrialRecon1 = new byte[64];
    }

    /// <summary>
    /// 估算一个块的写位成本（Q8 定点），与 <see cref="WriteBlock"/> 的写出顺序逐项对偶：
    /// 全零块只写 EOB；否则按扫描顺序写 token、幅度与符号位，末位不足 15 时补 EOB。
    /// </summary>
    private static int EstimateBlockBits(
        int plane,
        int firstCoefficient,
        int context,
        ReadOnlySpan<int> block,
        out bool hasNonZero)
    {
        var last = -1;
        for (var position = 15; position >= firstCoefficient; position--)
        {
            if (block[Scan[position]] != 0)
            {
                last = position;
                break;
            }
        }

        hasNonZero = last >= firstCoefficient;
        if (!hasNonZero)
        {
            var row = CoefficientRow(plane, firstCoefficient, context);
            return Vp8RateModel.TokenCost[row * 12 + 11];
        }

        var bits = 0;
        var previousWasZero = false;
        var tokenContext = context;
        for (var position = firstCoefficient; position <= last; position++)
        {
            var value = block[Scan[position]];
            var token = TokenFor(value);
            var row = CoefficientRow(plane, position, tokenContext);
            bits += previousWasZero
                ? Vp8RateModel.TokenCostSkipEob[(row * 12) + token]
                : Vp8RateModel.TokenCost[(row * 12) + token];
            if (token != 0)
            {
                // 幅度位按 1 bit/位计（Pcat 各位概率均在 129..255，偏离 < 0.05 bit/位），
                // 符号位固定 1 bit。
                bits += (Vp8RateModel.MagnitudeBits[token] + 1) * Vp8RateModel.Scale;
            }

            tokenContext = Math.Min(Math.Abs(value), 2);
            previousWasZero = value == 0;
        }

        if (last < 15)
        {
            var row = CoefficientRow(plane, last + 1, tokenContext);
            bits += previousWasZero
                ? Vp8RateModel.TokenCostSkipEob[(row * 12) + 11]
                : Vp8RateModel.TokenCost[(row * 12) + 11];
        }

        return bits;
    }

    private static int CoefficientRow(int plane, int position, int context)
    {
        var band = Vp8Tables.CoeffBands[Math.Clamp(position, 0, 15)];
        return ((plane * 8) + band) * 3 + context;
    }

    /// <summary>
    /// 试算一个 I16 模式：预测、变换、量化、位成本估计、反量化重建与 SSD。
    /// 结果写入 <paramref name="workspace"/> 的 Coeffs / Y2Quantized / ReconOut，返回 Q8 位成本。
    /// </summary>
    private static int TrialI16Mode(
        RdWorkspace workspace,
        Span<byte> y,
        int yStride,
        int x0,
        int y0,
        int mode,
        ReadOnlySpan<int> dequant,
        ReadOnlySpan<byte> aboveNonZero,
        ReadOnlySpan<byte> leftNonZero,
        int y2Context,
        long lambda,
        out long ssd)
    {
        Vp8Prediction.Predict16(y, yStride, x0, y0, mode, workspace.Prediction);
        GatherResidual(y, yStride, x0, y0, workspace.Prediction, workspace.Residual);
        TransformY(workspace.Residual, workspace.Coeffs, workspace.Y2);

        workspace.Y2.AsSpan(0, 16).CopyTo(workspace.Y2Quantized);
        QuantizeRdBlock(workspace.Y2Quantized, plane: 1, firstCoefficient: 0, y2Context, dequant[0], dequant[1], lambda);

        var rate = Vp8RateModel.KfYModeCost[mode] + Vp8RateModel.UvModeCost[0];
        rate += EstimateBlockBits(1, 0, y2Context, workspace.Y2Quantized, out _);

        // 宏块内 16 个 AC 块的非零上下文按解码顺序传递；试算用本地副本，不触碰全局上下文。
        Span<byte> above = stackalloc byte[4];
        Span<byte> left = stackalloc byte[4];
        aboveNonZero[..4].CopyTo(above);
        leftNonZero[..4].CopyTo(left);
        for (var b = 0; b < 16; b++)
        {
            var bx = b & 3;
            var by = b >> 2;
            var blockContext = left[by] + above[bx];
            var coefficients = workspace.Coeffs.AsSpan(b * 16, 16);
            QuantizeRdBlock(coefficients, plane: 0, firstCoefficient: 1, blockContext, dequant[2], dequant[3], lambda);

            rate += EstimateBlockBits(0, 1, blockContext, coefficients, out var nonZero);
            left[by] = nonZero ? (byte)1 : (byte)0;
            above[bx] = left[by];
        }

        Vp8Decoder.DequantizeBlock(workspace.Y2Quantized, dequant[0], dequant[1], workspace.Y2Dequantized);
        Vp8Decoder.InverseWht(workspace.Y2Dequantized, workspace.DcRecon);

        var sum = 0L;
        for (var b = 0; b < 16; b++)
        {
            var bx = b & 3;
            var by = b >> 2;
            workspace.Block[0] = workspace.DcRecon[b];
            for (var i = 1; i < 16; i++)
            {
                workspace.Block[i] = workspace.Coeffs[(b * 16) + i] * dequant[3];
            }

            Vp8Decoder.InverseDct(workspace.Block, workspace.Recon);
            for (var row = 0; row < 4; row++)
            {
                for (var col = 0; col < 4; col++)
                {
                    var py = (by * 4) + row;
                    var px = (bx * 4) + col;
                    var value = Clamp(workspace.Prediction[(py * 16) + px] + workspace.Recon[(row * 4) + col]);
                    workspace.ReconOut[(py * 16) + px] = value;
                    var d = y[((y0 + py + 1) * yStride) + x0 + px + 1] - value;
                    sum += d * d;
                }
            }
        }

        ssd = sum;
        return rate;
    }

    /// <summary>
    /// 试算一个 8×8 色度模式：四模式预测、四个 4×4 块的变换量化、位成本与 SSD。
    /// 结果写入 <paramref name="workspace"/> 的 ChromaCoeffs / ChromaRecon，返回 Q8 位成本。
    /// </summary>
    /// <summary>色度模式的 8×8 SAD，用于三模式预筛；不进入变换与 DP。</summary>
    private static int ChromaSad(
        ReadOnlySpan<byte> plane,
        int stride,
        int x0,
        int y0,
        int mode,
        RdWorkspace workspace)
    {
        Vp8Prediction.Predict8(plane, stride, x0, y0, mode, workspace.ChromaPrediction);
        var sad = 0;
        for (var py = 0; py < 8; py++)
        {
            for (var px = 0; px < 8; px++)
            {
                sad += Math.Abs(plane[((y0 + py + 1) * stride) + x0 + px + 1] - workspace.ChromaPrediction[(py * 8) + px]);
            }
        }

        return sad;
    }

    private static int TrialChromaMode(
        RdWorkspace workspace,
        Span<byte> plane,
        int stride,
        int x0,
        int y0,
        int mode,
        ReadOnlySpan<int> dequant,
        ReadOnlySpan<byte> aboveNonZero,
        ReadOnlySpan<byte> leftNonZero,
        long lambda,
        out long ssd)
    {
        Vp8Prediction.Predict8(plane, stride, x0, y0, mode, workspace.ChromaPrediction);
        GatherChromaResidual(plane, stride, x0, y0, workspace.ChromaPrediction, workspace.ChromaResidual);

        var rate = (int)Vp8RateModel.UvModeCost[mode];
        Span<byte> above = stackalloc byte[2];
        Span<byte> left = stackalloc byte[2];
        aboveNonZero[..2].CopyTo(above);
        leftNonZero[..2].CopyTo(left);

        var sum = 0L;
        for (var j = 0; j < 4; j++)
        {
            var bx = j & 1;
            var by = j >> 1;
            for (var row = 0; row < 4; row++)
            {
                for (var col = 0; col < 4; col++)
                {
                    workspace.Block[(row * 4) + col] = workspace.ChromaResidual[((by * 4) + row) * 8 + (bx * 4) + col];
                }
            }

            ForwardDct4x4(workspace.Block, workspace.Block);
            QuantizeRdBlock(workspace.Block, plane: 2, firstCoefficient: 0, context: left[by] + above[bx], dequant[4], dequant[5], lambda);

            rate += EstimateBlockBits(2, 0, left[by] + above[bx], workspace.Block, out var nonZero);
            left[by] = nonZero ? (byte)1 : (byte)0;
            above[bx] = left[by];

            workspace.Block.AsSpan(0, 16).CopyTo(workspace.ChromaCoeffs.AsSpan(j * 16, 16));

            for (var i = 0; i < 16; i++)
            {
                workspace.Block[i] *= i == 0 ? dequant[4] : dequant[5];
            }

            Vp8Decoder.InverseDct(workspace.Block, workspace.Recon);
            for (var row = 0; row < 4; row++)
            {
                for (var col = 0; col < 4; col++)
                {
                    var px = (bx * 4) + col;
                    var py = (by * 4) + row;
                    var value = Clamp(workspace.ChromaPrediction[(py * 8) + px] + workspace.Recon[(row * 4) + col]);
                    workspace.ChromaRecon[(py * 8) + px] = value;
                    var d = plane[((y0 + py + 1) * stride) + x0 + px + 1] - value;
                    sum += d * d;
                }
            }
        }

        ssd = sum;
        return rate;
    }
}
