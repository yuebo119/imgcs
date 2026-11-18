// 测试侧的双精度 IDCT 参考：只存在于测试工程（ADR-005 允许浮点仅在测试侧）。
namespace ImgCs.TestKit;

public static class ReferenceIdct
{
    private static readonly double[] Cos = BuildCos();

    private static double[] BuildCos()
    {
        var table = new double[64];
        for (var i = 0; i < 8; i++)
        {
            for (var u = 0; u < 8; u++)
            {
                var c = u == 0 ? 1.0 / Math.Sqrt(2) : 1.0;
                table[i * 8 + u] = c * Math.Cos((2 * i + 1) * u * Math.PI / 16);
            }
        }

        return table;
    }

    /// <summary>对 64 个反量化系数做双精度 8×8 IDCT，输出 8×8 像素（含 +128 电平偏移与截断）。</summary>
    public static void Transform(ReadOnlySpan<int> coefficients, Span<byte> output)
    {
        for (var y = 0; y < 8; y++)
        {
            for (var x = 0; x < 8; x++)
            {
                var sum = 0.0;
                for (var v = 0; v < 8; v++)
                {
                    for (var u = 0; u < 8; u++)
                    {
                        sum += coefficients[v * 8 + u] * Cos[y * 8 + v] * Cos[x * 8 + u];
                    }
                }

                var value = (int)Math.Round(sum / 4.0) + 128;
                output[y * 8 + x] = (byte)(value < 0 ? 0 : value > 255 ? 255 : value);
            }
        }
    }
}
