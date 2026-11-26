// 快速整数 IDCT（Loeffler 分解，13 位定点）：8 点 1-D 变换的偶/奇部分解，运算量约为矩阵法的 1/10。
// 生产路径已接入（JpegDecoder.TransformMcuRow）；常量由 cos(k*pi/16) * 8192 四舍五入得到。
// kernel: jpeg.idct.scalar
// falsified: BL-1
namespace ImgCs.Codecs.Jpeg.Kernels;

internal static class FastIdct
{
    private const int ConstBits = 13;
    private const int Pass1Bits = 2;

    private const int Fix0298631336 = 2446;   // 0.298631336 * 8192
    private const int Fix0390180644 = 3196;   // 0.390180644
    private const int Fix0541196100 = 4433;   // 0.541196100
    private const int Fix0765366865 = 6270;   // 0.765366865
    private const int Fix0899976223 = 7373;   // 0.899976223
    private const int Fix1175875602 = 9633;   // 1.175875602
    private const int Fix1501321110 = 12299;  // 1.501321110
    private const int Fix1847759065 = 15137;  // 1.847759065
    private const int Fix1961570560 = 16069;  // 1.961570560
    private const int Fix2053119869 = 16819;  // 2.053119869
    private const int Fix2562915447 = 20995;  // 2.562915447
    private const int Fix3072711026 = 25172;  // 3.072711026

    /// <summary>单块 8×8 反变换并写出到目标平面（与 Idct.Transform 同签名）。</summary>
    public static void Transform(ReadOnlySpan<int> coefficients, Span<int> scratch, Span<byte> destination, int destinationOffset, int stride)
    {
        // 第一遍：列
        for (var column = 0; column < 8; column++)
        {
            var offset = column;
            var f0 = coefficients[offset];
            var f1 = coefficients[offset + 8];
            var f2 = coefficients[offset + 16];
            var f3 = coefficients[offset + 24];
            var f4 = coefficients[offset + 32];
            var f5 = coefficients[offset + 40];
            var f6 = coefficients[offset + 48];
            var f7 = coefficients[offset + 56];

            var z2 = f2;
            var z3 = f6;
            var z1 = (z2 + z3) * Fix0541196100;
            var tmp2 = z1 + z3 * -Fix1847759065;
            var tmp3 = z1 + z2 * Fix0765366865;

            var tmp0 = (f0 + f4) << ConstBits;
            var tmp1 = (f0 - f4) << ConstBits;

            var tmp10 = tmp0 + tmp3;
            var tmp13 = tmp0 - tmp3;
            var tmp11 = tmp1 + tmp2;
            var tmp12 = tmp1 - tmp2;

            tmp0 = f7;
            tmp1 = f5;
            tmp2 = f3;
            tmp3 = f1;

            z1 = tmp0 + tmp3;
            z2 = tmp1 + tmp2;
            z3 = tmp0 + tmp2;
            var z4 = tmp1 + tmp3;
            var z5 = (z3 + z4) * Fix1175875602;

            tmp0 *= Fix0298631336;
            tmp1 *= Fix2053119869;
            tmp2 *= Fix3072711026;
            tmp3 *= Fix1501321110;
            z1 *= -Fix0899976223;
            z2 *= -Fix2562915447;
            z3 *= -Fix1961570560;
            z4 *= -Fix0390180644;

            z3 += z5;
            z4 += z5;

            tmp0 += z1 + z3;
            tmp1 += z2 + z4;
            tmp2 += z2 + z3;
            tmp3 += z1 + z4;

            scratch[column] = Descale(tmp10 + tmp3, ConstBits - Pass1Bits);
            scratch[column + 56] = Descale(tmp10 - tmp3, ConstBits - Pass1Bits);
            scratch[column + 8] = Descale(tmp11 + tmp2, ConstBits - Pass1Bits);
            scratch[column + 48] = Descale(tmp11 - tmp2, ConstBits - Pass1Bits);
            scratch[column + 16] = Descale(tmp12 + tmp1, ConstBits - Pass1Bits);
            scratch[column + 40] = Descale(tmp12 - tmp1, ConstBits - Pass1Bits);
            scratch[column + 24] = Descale(tmp13 + tmp0, ConstBits - Pass1Bits);
            scratch[column + 32] = Descale(tmp13 - tmp0, ConstBits - Pass1Bits);
        }

        // 第二遍：行（读 scratch，写到目标行）
        for (var row = 0; row < 8; row++)
        {
            var offset = row * 8;
            var f0 = scratch[offset];
            var f1 = scratch[offset + 1];
            var f2 = scratch[offset + 2];
            var f3 = scratch[offset + 3];
            var f4 = scratch[offset + 4];
            var f5 = scratch[offset + 5];
            var f6 = scratch[offset + 6];
            var f7 = scratch[offset + 7];

            var z2 = f2;
            var z3 = f6;
            var z1 = (z2 + z3) * Fix0541196100;
            var tmp2 = z1 + z3 * -Fix1847759065;
            var tmp3 = z1 + z2 * Fix0765366865;

            var tmp0 = (f0 + f4) << ConstBits;
            var tmp1 = (f0 - f4) << ConstBits;

            var tmp10 = tmp0 + tmp3;
            var tmp13 = tmp0 - tmp3;
            var tmp11 = tmp1 + tmp2;
            var tmp12 = tmp1 - tmp2;

            tmp0 = f7;
            tmp1 = f5;
            tmp2 = f3;
            tmp3 = f1;

            z1 = tmp0 + tmp3;
            z2 = tmp1 + tmp2;
            z3 = tmp0 + tmp2;
            var z4 = tmp1 + tmp3;
            var z5 = (z3 + z4) * Fix1175875602;

            tmp0 *= Fix0298631336;
            tmp1 *= Fix2053119869;
            tmp2 *= Fix3072711026;
            tmp3 *= Fix1501321110;
            z1 *= -Fix0899976223;
            z2 *= -Fix2562915447;
            z3 *= -Fix1961570560;
            z4 *= -Fix0390180644;

            z3 += z5;
            z4 += z5;

            tmp0 += z1 + z3;
            tmp1 += z2 + z4;
            tmp2 += z2 + z3;
            tmp3 += z1 + z4;

            var rowStart = destinationOffset + row * stride;
            destination[rowStart] = ClampSample(tmp10 + tmp3);
            destination[rowStart + 7] = ClampSample(tmp10 - tmp3);
            destination[rowStart + 1] = ClampSample(tmp11 + tmp2);
            destination[rowStart + 6] = ClampSample(tmp11 - tmp2);
            destination[rowStart + 2] = ClampSample(tmp12 + tmp1);
            destination[rowStart + 5] = ClampSample(tmp12 - tmp1);
            destination[rowStart + 3] = ClampSample(tmp13 + tmp0);
            destination[rowStart + 4] = ClampSample(tmp13 - tmp0);
        }
    }

    private static int Descale(int value, int shift) => (value + (1 << (shift - 1))) >> shift;

    private static byte ClampSample(int value)
    {
        var sample = Descale(value, ConstBits + Pass1Bits + 3) + 128;
        return (byte)(sample < 0 ? 0 : sample > 255 ? 255 : sample);
    }
}
