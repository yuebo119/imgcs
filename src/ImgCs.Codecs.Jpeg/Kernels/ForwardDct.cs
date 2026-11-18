// 8×8 正向 DCT（T.81 A.3 变换式）：与 IDCT 相同的定点矩阵，两级 32/64 位累加，单次舍入后量化。
namespace ImgCs.Codecs.Jpeg.Kernels;

internal static class ForwardDct
{
    private const long Round = 1L << 33;
    private const int Shift = 34;

    private static readonly int[] Matrix =
    [
        46341, 64277, 60547, 54491, 46341, 36410, 25080, 12785,
        46341, 54491, 25080, -12785, -46341, -64277, -60547, -36410,
        46341, 36410, -25080, -64277, -46341, 12785, 60547, 54491,
        46341, 12785, -60547, -36410, 46341, 54491, -25080, -64277,
        46341, -12785, -60547, 36410, 46341, -54491, -25080, 64277,
        46341, -36410, -25080, 64277, -46341, -12785, 60547, -54491,
        46341, -54491, 25080, 12785, -46341, 64277, -60547, 36410,
        46341, -64277, 60547, -54491, 46341, -36410, 25080, -12785,
    ];

    private static readonly byte[] NaturalToZigZag = BuildNaturalToZigZag();

    private static byte[] BuildNaturalToZigZag()
    {
        var map = new byte[64];
        for (var zigzag = 0; zigzag < 64; zigzag++) map[ZigZag.ToNatural[zigzag]] = (byte)zigzag;
        return map;
    }

    /// <summary>
    /// 计算 DCT 并按 zigzag 顺序的量化表量化，结果写回 <paramref name="block"/>（自然顺序，量化后的整数）。
    /// </summary>
    public static void Transform(int[] block, int[] scratch, byte[] quantZigZag)
    {
        // 一级：按行做 8 点变换，结果 T[y][u]
        for (var y = 0; y < 8; y++)
        {
            var rowBase = y * 8;
            for (var u = 0; u < 8; u++)
            {
                var sum = 0;
                for (var x = 0; x < 8; x++) sum += block[rowBase + x] * Matrix[x * 8 + u];
                scratch[rowBase + u] = sum;
            }
        }

        // 二级：按列收敛并一次舍入，随后量化
        for (var v = 0; v < 8; v++)
        {
            for (var u = 0; u < 8; u++)
            {
                long sum = 0;
                for (var y = 0; y < 8; y++) sum += (long)scratch[y * 8 + u] * Matrix[y * 8 + v];
                var coefficient = (int)RoundShift(sum);
                var zigzag = NaturalToZigZag[v * 8 + u];
                var quant = quantZigZag[zigzag];
                block[v * 8 + u] = Quantize(coefficient, quant);
            }
        }
    }

    private static long RoundShift(long sum) => sum >= 0 ? (sum + Round) >> Shift : -((-sum + Round) >> Shift);

    private static int Quantize(int coefficient, int quant)
    {
        if (quant == 0) return coefficient;
        return coefficient >= 0
            ? (coefficient + quant / 2) / quant
            : -((-coefficient + quant / 2) / quant);
    }
}
