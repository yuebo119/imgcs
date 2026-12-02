// 像素转换内核三档一致性（DoD-6）：标量、Vector128、Vector256 输出逐字节一致，覆盖 SIMD 分组的边界宽度。
using ImgCs.Core.Pixels;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Kernel")]
public class PixelOpsTests
{
    private static readonly int[] Widths = [1, 2, 3, 4, 5, 6, 7, 8, 9, 15, 16, 17, 23, 32, 33, 64];

    [Fact]
    public void RgbaToRgb_AllTiersMatch()
    {
        foreach (var width in Widths)
        {
            const int height = 3;
            var rgba = BuildRgba(width, height);
            var scalar = new byte[width * height * 3];
            PixelOps.RgbaToRgbScalar(rgba, width * 4, scalar, width * 3, width, height, false);
            var v128 = new byte[width * height * 3];
            PixelOps.RgbaToRgbVector128(rgba, width * 4, v128, width * 3, width, height, false);
            var v256 = new byte[width * height * 3];
            PixelOps.RgbaToRgbVector256(rgba, width * 4, v256, width * 3, width, height, false);
            Assert.Equal(scalar, v128);
            Assert.Equal(scalar, v256);
        }
    }

    [Fact]
    public void RgbaToBgr_AllTiersMatchWithChannelSwap()
    {
        foreach (var width in Widths)
        {
            const int height = 2;
            var rgba = BuildRgba(width, height);
            var scalar = new byte[width * height * 3];
            PixelOps.RgbaToRgbScalar(rgba, width * 4, scalar, width * 3, width, height, true);
            var v128 = new byte[width * height * 3];
            PixelOps.RgbaToRgbVector128(rgba, width * 4, v128, width * 3, width, height, true);
            var v256 = new byte[width * height * 3];
            PixelOps.RgbaToRgbVector256(rgba, width * 4, v256, width * 3, width, height, true);
            Assert.Equal(scalar, v128);
            Assert.Equal(scalar, v256);
            for (var i = 0; i < width * height; i++)
            {
                Assert.Equal(rgba[i * 4 + 2], scalar[i * 3]);
                Assert.Equal(rgba[i * 4], scalar[i * 3 + 2]);
            }
        }
    }

    [Fact]
    public void RgbaToGray_AllTiersMatch()
    {
        foreach (var width in Widths)
        {
            const int height = 2;
            var rgba = BuildRgba(width, height);
            var scalar = new byte[width * height];
            PixelOps.RgbaToGrayScalar(rgba, width * 4, scalar, width, width, height);
            var v128 = new byte[width * height];
            PixelOps.RgbaToGrayVector128(rgba, width * 4, v128, width, width, height);
            var v256 = new byte[width * height];
            PixelOps.RgbaToGrayVector256(rgba, width * 4, v256, width, width, height);
            Assert.Equal(scalar, v128);
            Assert.Equal(scalar, v256);
            for (var i = 0; i < width * height; i++) Assert.Equal(rgba[i * 4], scalar[i]);
        }
    }

    [Fact]
    public void GrayToRgba_AllTiersMatch()
    {
        foreach (var width in Widths)
        {
            const int height = 2;
            var gray = new byte[width * height];
            new Random(3).NextBytes(gray);
            var scalar = new byte[width * height * 4];
            PixelOps.GrayToRgbaScalar(gray, width, scalar, width * 4, width, height);
            var v128 = new byte[width * height * 4];
            PixelOps.GrayToRgbaVector128(gray, width, v128, width * 4, width, height);
            var v256 = new byte[width * height * 4];
            PixelOps.GrayToRgbaVector256(gray, width, v256, width * 4, width, height);
            Assert.Equal(scalar, v128);
            Assert.Equal(scalar, v256);
            for (var i = 0; i < width * height; i++)
            {
                Assert.Equal(255, scalar[i * 4 + 3]);
                Assert.Equal(gray[i], scalar[i * 4]);
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Rgb24ToRgba_AllTiersMatch(bool swapRedBlue)
    {
        foreach (var width in Widths)
        {
            const int height = 2;
            var rgb = new byte[width * height * 3];
            new Random(5).NextBytes(rgb);
            var scalar = new byte[width * height * 4];
            PixelOps.Rgb24ToRgbaScalar(rgb, width * 3, scalar, width * 4, width, height, swapRedBlue);
            var v128 = new byte[width * height * 4];
            PixelOps.Rgb24ToRgbaVector128(rgb, width * 3, v128, width * 4, width, height, swapRedBlue);
            var v256 = new byte[width * height * 4];
            PixelOps.Rgb24ToRgbaVector256(rgb, width * 3, v256, width * 4, width, height, swapRedBlue);
            Assert.Equal(scalar, v128);
            Assert.Equal(scalar, v256);
            for (var i = 0; i < width * height; i++)
            {
                Assert.Equal(255, scalar[i * 4 + 3]);
                var first = swapRedBlue ? rgb[i * 3 + 2] : rgb[i * 3];
                Assert.Equal(first, scalar[i * 4]);
            }
        }
    }

    [Fact]
    public void RgbaToBgra_AllTiersMatch()
    {
        foreach (var width in Widths)
        {
            const int height = 2;
            var rgba = new byte[width * height * 4];
            new Random(13).NextBytes(rgba);
            var scalar = new byte[width * height * 4];
            PixelOps.RgbaToBgraScalar(rgba, width * 4, scalar, width * 4, width, height);
            var v128 = new byte[width * height * 4];
            PixelOps.RgbaToBgraVector128(rgba, width * 4, v128, width * 4, width, height);
            var v256 = new byte[width * height * 4];
            PixelOps.RgbaToBgraVector256(rgba, width * 4, v256, width * 4, width, height);
            Assert.Equal(scalar, v128);
            Assert.Equal(scalar, v256);
            for (var i = 0; i < width * height; i++)
            {
                Assert.Equal(rgba[i * 4 + 2], scalar[i * 4]);
                Assert.Equal(rgba[i * 4], scalar[i * 4 + 2]);
                Assert.Equal(rgba[i * 4 + 3], scalar[i * 4 + 3]);
            }
        }
    }

    [Fact]
    public void Expand1BitToRgba_AllTiersMatch()
    {
        foreach (var width in Widths)
        {
            const int height = 2;
            var rowBytes = (width + 7) / 8;
            var bits = new byte[rowBytes * height];
            new Random(7).NextBytes(bits);
            var scalar = new byte[width * height * 4];
            PixelOps.Expand1BitToRgbaScalar(bits, rowBytes, scalar, width * 4, width, height);
            var v128 = new byte[width * height * 4];
            PixelOps.Expand1BitToRgbaVector128(bits, rowBytes, v128, width * 4, width, height);
            var v256 = new byte[width * height * 4];
            PixelOps.Expand1BitToRgbaVector256(bits, rowBytes, v256, width * 4, width, height);
            Assert.Equal(scalar, v128);
            Assert.Equal(scalar, v256);
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    var bit = (bits[y * rowBytes + (x >> 3)] >> (7 - (x & 7))) & 1;
                    var expected = bit == 1 ? 0 : 255;
                    Assert.Equal((byte)expected, scalar[(y * width + x) * 4]);
                    Assert.Equal(255, scalar[(y * width + x) * 4 + 3]);
                }
            }
        }
    }

    [Fact]
    public void HasAlpha_AllTiersAgree()
    {
        foreach (var width in Widths)
        {
            const int height = 2;
            var opaque = BuildRgba(width, height);
            Assert.False(PixelOps.HasAlphaScalar(opaque, width * 4, width, height));
            Assert.False(PixelOps.HasAlphaVector128(opaque, width * 4, width, height));
            Assert.False(PixelOps.HasAlphaVector256(opaque, width * 4, width, height));

            var transparent = (byte[])opaque.Clone();
            transparent[(width - 1) * 4 + 3] = 254;
            Assert.True(PixelOps.HasAlphaScalar(transparent, width * 4, width, height));
            Assert.True(PixelOps.HasAlphaVector128(transparent, width * 4, width, height));
            Assert.True(PixelOps.HasAlphaVector256(transparent, width * 4, width, height));
        }
    }

    [Fact]
    public void ScanGrayAndAlpha_AllTiersAgree()
    {
        foreach (var width in Widths)
        {
            const int height = 2;
            var gray = new byte[width * height * 4];
            for (var i = 0; i < width * height; i++)
            {
                var value = (byte)(i * 7);
                gray[i * 4] = value;
                gray[i * 4 + 1] = value;
                gray[i * 4 + 2] = value;
                gray[i * 4 + 3] = 255;
            }

            Assert.Equal((true, true), PixelOps.ScanGrayAndAlphaScalar(gray, width * 4, width, height));
            Assert.Equal((true, true), PixelOps.ScanGrayAndAlphaVector128(gray, width * 4, width, height));
            Assert.Equal((true, true), PixelOps.ScanGrayAndAlphaVector256(gray, width * 4, width, height));

            var colored = (byte[])gray.Clone();
            colored[(width - 1) * 4 + 1] ^= 0x40;
            var transparent = (byte[])gray.Clone();
            transparent[3] = 0;
            Assert.Equal((false, true), PixelOps.ScanGrayAndAlphaScalar(colored, width * 4, width, height));
            Assert.Equal((false, true), PixelOps.ScanGrayAndAlphaVector128(colored, width * 4, width, height));
            Assert.Equal((false, true), PixelOps.ScanGrayAndAlphaVector256(colored, width * 4, width, height));
            Assert.Equal((true, false), PixelOps.ScanGrayAndAlphaScalar(transparent, width * 4, width, height));
            Assert.Equal((true, false), PixelOps.ScanGrayAndAlphaVector128(transparent, width * 4, width, height));
            Assert.Equal((true, false), PixelOps.ScanGrayAndAlphaVector256(transparent, width * 4, width, height));
        }
    }

    private static byte[] BuildRgba(int width, int height)
    {
        var rgba = new byte[width * height * 4];
        new Random(11).NextBytes(rgba);
        for (var i = 3; i < rgba.Length; i += 4) rgba[i] = 255;
        return rgba;
    }
}
