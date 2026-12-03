// VP8 编码的预测与变换分片：DC 预测、残差收集、4×4 DCT / WHT、量化。
// 与解码侧 Predict16/Predict8/InverseDct/InverseWht 严格对偶。
namespace ImgCs.Codecs.Webp.Vp8;

internal static partial class Vp8Encoder
{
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
}
