// IR-04（ADR-035）：缩放 alpha 预乘。默认关闭时逐字节不变；开启后透明边缘不渗背景色。
using ImgCs.Imaging;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Imaging")]
public class ResizePremultiplyTests
{
    [Fact]
    public void DefaultOff_IsByteIdentical()
    {
        var source = BuildHalfTransparent(8, 8);
        var withDefault = new byte[4 * 4 * 4];
        var withExplicitFalse = new byte[4 * 4 * 4];

        Assert.True(ImageOps.Resize(new ImageView(source, 8, 8, 32), withDefault, 4, 4, 16, ResizeOptions.Default, out var e1), e1.ToString());
        Assert.True(ImageOps.Resize(new ImageView(source, 8, 8, 32), withExplicitFalse, 4, 4, 16, new ResizeOptions { PremultiplyAlpha = false }, out var e2), e2.ToString());
        Assert.Equal(withDefault, withExplicitFalse);
    }

    [Fact]
    public void FullyTransparent_ColorsBecomeZero()
    {
        var source = new byte[4 * 4 * 4];
        for (var i = 0; i < source.Length; i += 4)
        {
            source[i] = 255;
            source[i + 1] = 255;
            source[i + 2] = 255;
            source[i + 3] = 0;
        }

        var destination = new byte[2 * 2 * 4];
        Assert.True(ImageOps.Resize(new ImageView(source, 4, 4, 16), destination, 2, 2, 8, new ResizeOptions { PremultiplyAlpha = true }, out var error), error.ToString());
        for (var i = 0; i < destination.Length; i += 4)
        {
            Assert.Equal(0, destination[i]);
            Assert.Equal(0, destination[i + 1]);
            Assert.Equal(0, destination[i + 2]);
        }
    }

    [Fact]
    public void OpaqueImage_PremultiplyKeepsBytes()
    {
        var source = BuildOpaqueGradient(8, 8);
        var plain = new byte[4 * 4 * 4];
        var premultiplied = new byte[4 * 4 * 4];

        Assert.True(ImageOps.Resize(new ImageView(source, 8, 8, 32), plain, 4, 4, 16, ResizeOptions.Default, out var e1), e1.ToString());
        Assert.True(ImageOps.Resize(new ImageView(source, 8, 8, 32), premultiplied, 4, 4, 16, new ResizeOptions { PremultiplyAlpha = true }, out var e2), e2.ToString());
        Assert.Equal(plain, premultiplied);
    }

    [Fact]
    public void TransparentEdge_DoesNotBleedBackgroundColor()
    {
        // 左半红色不透明，右半蓝色全透明：不预乘会把蓝色带进边界，预乘后边界保持红色。
        var source = BuildHalfTransparent(8, 8);
        var plain = new byte[4 * 4 * 4];
        var premultiplied = new byte[4 * 4 * 4];
        Assert.True(ImageOps.Resize(new ImageView(source, 8, 8, 32), plain, 4, 4, 16, ResizeOptions.Default, out var e1), e1.ToString());
        Assert.True(ImageOps.Resize(new ImageView(source, 8, 8, 32), premultiplied, 4, 4, 16, new ResizeOptions { PremultiplyAlpha = true }, out var e2), e2.ToString());

        // 取中心行最靠近分界的两个像素比较蓝色分量。
        var y = 2;
        var plainBlue = plain[(y * 4 + 1) * 4 + 2];
        var premultipliedBlue = premultiplied[(y * 4 + 1) * 4 + 2];
        Assert.True(premultipliedBlue < plainBlue, $"预乘应减少透明像素的颜色渗入（预乘 {premultipliedBlue}，不预乘 {plainBlue}）");

        var plainRed = plain[(y * 4 + 2) * 4];
        var premultipliedRed = premultiplied[(y * 4 + 2) * 4];
        Assert.True(premultipliedRed >= plainRed, $"预乘应保持不透明侧红色（预乘 {premultipliedRed}，不预乘 {plainRed}）");
    }

    private static byte[] BuildHalfTransparent(int width, int height)
    {
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var offset = (y * width + x) * 4;
                if (x < width / 2)
                {
                    pixels[offset] = 255;
                    pixels[offset + 1] = 0;
                    pixels[offset + 2] = 0;
                    pixels[offset + 3] = 255;
                }
                else
                {
                    pixels[offset] = 0;
                    pixels[offset + 1] = 0;
                    pixels[offset + 2] = 255;
                    pixels[offset + 3] = 0;
                }
            }
        }

        return pixels;
    }

    private static byte[] BuildOpaqueGradient(int width, int height)
    {
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var offset = (y * width + x) * 4;
                pixels[offset] = (byte)(x * 30);
                pixels[offset + 1] = (byte)(y * 30);
                pixels[offset + 2] = (byte)((x + y) * 15);
                pixels[offset + 3] = 255;
            }
        }

        return pixels;
    }
}
