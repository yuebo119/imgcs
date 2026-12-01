// JPEG 色彩转换三档一致性（DoD-6）：标量、Vector128、饱和打包（Vector256 路径）输出逐字节一致。
// Q7 定点档是独立精度档（最大差 1 LSB），不参与逐字节一致断言。
using System.Runtime.Intrinsics.X86;
using ImgCs.Codecs.Jpeg.Kernels;
using ImgCs.Core.Simd;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Jpeg")]
public class JpegColorTests
{
    private static readonly int[] Widths = [1, 3, 4, 7, 8, 9, 15, 16, 17, 31, 64, 1920];

    [Fact]
    public void YCbCrToRgba_DispatchMatchesSelectedTier()
    {
        const int width = 64;
        var random = new Random(29);
        var y = new byte[width];
        var cb = new byte[width];
        var cr = new byte[width];
        random.NextBytes(y);
        random.NextBytes(cb);
        random.NextBytes(cr);

        var expected = new byte[width * 4];
        if (SimdCaps.Avx2) ColorConvert.YCbCrToRgbaQ7Vector256(y, cb, cr, expected, width);
        else if (SimdCaps.Sse41) ColorConvert.YCbCrToRgbaQ7(y, cb, cr, expected, width);
        else if (SimdCaps.Vector256Accelerated) ColorConvert.YCbCrToRgbaPacked(y, cb, cr, expected, width);
        else ColorConvert.YCbCrToRgbaVector128(y, cb, cr, expected, width);

        var actual = new byte[width * 4];
        ColorConvert.YCbCrToRgba(y, cb, cr, actual, width);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void YCbCrToRgba_AllTiersMatchOnRandomInput()
    {
        var random = new Random(19);
        foreach (var width in Widths)
        {
            var y = new byte[width];
            var cb = new byte[width];
            var cr = new byte[width];
            random.NextBytes(y);
            random.NextBytes(cb);
            random.NextBytes(cr);

            var scalar = new byte[width * 4];
            ColorConvert.YCbCrToRgbaScalar(y, cb, cr, scalar, width);
            var v128 = new byte[width * 4];
            ColorConvert.YCbCrToRgbaVector128(y, cb, cr, v128, width);
            var packed = new byte[width * 4];
            ColorConvert.YCbCrToRgbaPacked(y, cb, cr, packed, width);

            Assert.Equal(scalar, v128);
            Assert.Equal(scalar, packed);
        }
    }

    [Fact]
    public void YCbCrToRgba_AllTiersMatchOnExtremes()
    {
        // 覆盖 clamp 边界：全 0、全 255、以及 Cb/Cr 取极值时的越界预测
        int[][] combos =
        [
            [0, 0, 0], [255, 255, 255], [0, 255, 255], [255, 0, 0], [255, 255, 0], [128, 0, 255], [128, 255, 0],
        ];

        foreach (var combo in combos)
        {
            foreach (var width in Widths)
            {
                var y = Enumerable.Repeat((byte)combo[0], width).ToArray();
                var cb = Enumerable.Repeat((byte)combo[1], width).ToArray();
                var cr = Enumerable.Repeat((byte)combo[2], width).ToArray();

                var scalar = new byte[width * 4];
                ColorConvert.YCbCrToRgbaScalar(y, cb, cr, scalar, width);
                var v128 = new byte[width * 4];
                ColorConvert.YCbCrToRgbaVector128(y, cb, cr, v128, width);
                var packed = new byte[width * 4];
                ColorConvert.YCbCrToRgbaPacked(y, cb, cr, packed, width);

                Assert.Equal(scalar, v128);
                Assert.Equal(scalar, packed);
                for (var i = 0; i < width; i++) Assert.Equal(255, scalar[i * 4 + 3]);
            }
        }
    }

    /// <summary>
    /// Q7 定点档（生产默认，Vector128&lt;short&gt;）与 Q16 档（Vector256&lt;int&gt;）的精度差：
    /// 定点宽度从 16 位降到 7 位，允许最大差 1 LSB，但整体误差必须很小（PSNR ≥ 50 dB）。
    /// </summary>
    [Fact]
    public void YCbCrToRgbaQ7_WithinOneLsbOfQ16()
    {
        var random = new Random(23);
        foreach (var width in Widths)
        {
            var y = new byte[width];
            var cb = new byte[width];
            var cr = new byte[width];
            random.NextBytes(y);
            random.NextBytes(cb);
            random.NextBytes(cr);

            var q16 = new byte[width * 4];
            ColorConvert.YCbCrToRgbaPacked(y, cb, cr, q16, width);

            if (!Sse41.IsSupported) continue;

            var q7 = new byte[width * 4];
            ColorConvert.YCbCrToRgbaQ7(y, cb, cr, q7, width);

            double sumSq = 0;
            long count = 0;
            for (var i = 0; i < width; i++)
            {
                for (var c = 0; c < 3; c++)
                {
                    var delta = Math.Abs(q16[i * 4 + c] - q7[i * 4 + c]);
                    Assert.True(delta <= 1, $"像素 ({i},{c}) 差 {delta} 超过 1 LSB");
                    sumSq += (double)delta * delta;
                    count++;
                }
            }

            var mse = count > 0 ? sumSq / count : 0;
            var psnr = mse <= 0 ? double.PositiveInfinity : 10 * Math.Log10(255.0 * 255.0 / mse);
            Assert.True(psnr >= 50, $"Q7 对 Q16 PSNR {psnr:F2} dB 低于 50 dB");
        }
    }
}
