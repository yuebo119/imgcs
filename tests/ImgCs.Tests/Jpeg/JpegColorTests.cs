// JPEG 色彩转换三档一致性（DoD-6）：标量、Vector128、饱和打包（Vector256 路径）输出逐字节一致。
using ImgCs.Codecs.Jpeg.Kernels;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Jpeg")]
public class JpegColorTests
{
    private static readonly int[] Widths = [1, 3, 4, 7, 8, 9, 15, 16, 17, 31, 64, 1920];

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
}
