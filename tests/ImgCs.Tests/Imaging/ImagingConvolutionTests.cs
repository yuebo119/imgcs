// 卷积滤镜测试（ADR-017）：GaussianBlur 与 UnsharpMask 的不变量与方向性。
using ImgCs.Imaging;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Imaging")]
[Trait("Category", "imaging")]
public class ImagingConvolutionTests
{
    private static byte[] BuildSolid(int width, int height, byte r, byte g, byte b, byte a = 255)
    {
        var rgba = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            rgba[i * 4] = r;
            rgba[i * 4 + 1] = g;
            rgba[i * 4 + 2] = b;
            rgba[i * 4 + 3] = a;
        }

        return rgba;
    }

    /// <summary>左半黑右半白的竖边，用于观察模糊与锐化的方向性。</summary>
    private static byte[] BuildEdge(int width, int height)
    {
        var rgba = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var p = (y * width + x) * 4;
                var value = (byte)(x < width / 2 ? 0 : 255);
                rgba[p] = value;
                rgba[p + 1] = value;
                rgba[p + 2] = value;
                rgba[p + 3] = 255;
            }
        }

        return rgba;
    }

    [Fact]
    public void GaussianBlur_ConstantImageUnchanged()
    {
        const int width = 16;
        const int height = 12;
        var source = BuildSolid(width, height, 90, 140, 200, 77);
        var destination = new byte[source.Length];
        Assert.True(ImageOps.GaussianBlur(new ImageView(source, width, height, width * 4, PixelFormat.Rgba32), destination, width * 4, new GaussianBlurOptions { Sigma = 3.0 }, out var error), error.ToString());

        // 权重归一（末项补足到 65536）保证常量图不变；alpha 直通。
        for (var i = 0; i < width * height; i++)
        {
            Assert.InRange(destination[i * 4], 89, 91);
            Assert.InRange(destination[i * 4 + 1], 139, 141);
            Assert.InRange(destination[i * 4 + 2], 199, 201);
            Assert.Equal(77, destination[i * 4 + 3]);
        }
    }

    [Fact]
    public void GaussianBlur_SmallerSigmaStaysCloserToOriginal()
    {
        const int width = 24;
        const int height = 16;
        var source = BuildEdge(width, height);

        var light = new byte[source.Length];
        Assert.True(ImageOps.GaussianBlur(new ImageView(source, width, height, width * 4, PixelFormat.Rgba32), light, width * 4, new GaussianBlurOptions { Sigma = 0.6 }, out var error), error.ToString());

        var heavy = new byte[source.Length];
        Assert.True(ImageOps.GaussianBlur(new ImageView(source, width, height, width * 4, PixelFormat.Rgba32), heavy, width * 4, new GaussianBlurOptions { Sigma = 6.0 }, out error), error.ToString());

        // 边缘附近的过渡带宽度应随 sigma 增大。
        Assert.True(TransitionWidth(heavy, width, height) > TransitionWidth(light, width, height),
            $"大 sigma 的过渡带 {TransitionWidth(heavy, width, height)} 应宽于小 sigma {TransitionWidth(light, width, height)}");
    }

    /// <summary>统计中间行上既非纯黑也非纯白的像素数，作为过渡带宽度的度量。</summary>
    private static int TransitionWidth(byte[] rgba, int width, int height)
    {
        var y = height / 2;
        var count = 0;
        for (var x = 0; x < width; x++)
        {
            var value = rgba[(y * width + x) * 4];
            if (value is > 8 and < 247) count++;
        }

        return count;
    }

    [Fact]
    public void UnsharpMask_AmountZero_IsIdentity()
    {
        const int width = 12;
        const int height = 10;
        var source = BuildEdge(width, height);
        var destination = new byte[source.Length];
        Assert.True(ImageOps.UnsharpMask(new ImageView(source, width, height, width * 4, PixelFormat.Rgba32), destination, width * 4, new UnsharpMaskOptions { Sigma = 2.0, Amount = 0 }, out var error), error.ToString());
        Assert.Equal(source, destination);
    }

    [Fact]
    public void UnsharpMask_IncreasesEdgeContrast()
    {
        const int width = 24;
        const int height = 16;
        var source = BuildEdge(width, height);

        var blurred = new byte[source.Length];
        Assert.True(ImageOps.GaussianBlur(new ImageView(source, width, height, width * 4, PixelFormat.Rgba32), blurred, width * 4, new GaussianBlurOptions { Sigma = 2.0 }, out var error), error.ToString());

        var sharpened = new byte[source.Length];
        Assert.True(ImageOps.UnsharpMask(new ImageView(source, width, height, width * 4, PixelFormat.Rgba32), sharpened, width * 4, new UnsharpMaskOptions { Sigma = 2.0, Amount = 100 }, out error), error.ToString());

        // 锐化后边缘过渡带应比模糊后更陡（过渡像素更少）。
        Assert.True(TransitionWidth(sharpened, width, height) <= TransitionWidth(blurred, width, height),
            $"锐化后过渡带 {TransitionWidth(sharpened, width, height)} 应不宽于模糊后 {TransitionWidth(blurred, width, height)}");
    }

    [Fact]
    public void UnsharpMask_ThresholdSuppressesLowContrast()
    {
        const int width = 16;
        const int height = 12;
        var source = BuildSolid(width, height, 100, 100, 100);
        // 制造一个低反差噪点。
        source[(5 * width + 5) * 4] = 105;
        source[(5 * width + 5) * 4 + 1] = 105;
        source[(5 * width + 5) * 4 + 2] = 105;

        var destination = new byte[source.Length];
        Assert.True(ImageOps.UnsharpMask(new ImageView(source, width, height, width * 4, PixelFormat.Rgba32), destination, width * 4, new UnsharpMaskOptions { Sigma = 1.5, Amount = 200, Threshold = 50 }, out var error), error.ToString());

        // 反差 5 远低于阈值 50，不应被锐化放大。
        var index = (5 * width + 5) * 4;
        Assert.InRange(destination[index], 104, 106);
    }

    [Theory]
    [InlineData(0.05)]
    [InlineData(51.0)]
    public void GaussianBlur_SigmaOutOfRange_IsInvalidArgument(double sigma)
    {
        var source = BuildSolid(4, 4, 10, 20, 30);
        var destination = new byte[source.Length];
        Assert.False(ImageOps.GaussianBlur(new ImageView(source, 4, 4, 16, PixelFormat.Rgba32), destination, 16, new GaussianBlurOptions { Sigma = sigma }, out var error));
        Assert.Equal(ProcessingError.InvalidArgument, error);
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(501, 0)]
    [InlineData(100, -1)]
    [InlineData(100, 256)]
    public void UnsharpMask_OutOfRange_IsInvalidArgument(int amount, int threshold)
    {
        var source = BuildSolid(4, 4, 10, 20, 30);
        var destination = new byte[source.Length];
        Assert.False(ImageOps.UnsharpMask(new ImageView(source, 4, 4, 16, PixelFormat.Rgba32), destination, 16, new UnsharpMaskOptions { Amount = amount, Threshold = threshold }, out var error));
        Assert.Equal(ProcessingError.InvalidArgument, error);
    }

    [Fact]
    public void UnsharpMask_VerticalGradient_MatchesNonInPlaceReference()
    {
        // P0-C06：垂直趟曾就地读写，行 y 的输出污染后续行的上邻输入（纵向渐变图上整幅逐步过模糊）。
        // 参考用 GaussianBlur（水平→中间、垂直→目标，非就地）独立生成模糊图，再按 USM 公式（amount=100、
        // threshold=0）逐像素计算；两者共享同一 Q16 核，结果应逐字节一致。
        const int width = 8;
        const int height = 21;
        var source = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var value = (byte)(y * 12);
                var p = (y * width + x) * 4;
                source[p] = value;
                source[p + 1] = value;
                source[p + 2] = value;
                source[p + 3] = 255;
            }
        }

        var blurred = new byte[source.Length];
        Assert.True(ImageOps.GaussianBlur(new ImageView(source, width, height, width * 4, PixelFormat.Rgba32), blurred, width * 4, new GaussianBlurOptions { Sigma = 2.0 }, out var blurError), blurError.ToString());

        var sharpened = new byte[source.Length];
        Assert.True(ImageOps.UnsharpMask(new ImageView(source, width, height, width * 4, PixelFormat.Rgba32), sharpened, width * 4, new UnsharpMaskOptions { Sigma = 2.0, Amount = 100 }, out var error), error.ToString());

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var p = (y * width + x) * 4;
                var expected = Math.Clamp(2 * source[p] - blurred[p], 0, 255);
                Assert.Equal(expected, sharpened[p]);
                Assert.Equal(255, sharpened[p + 3]);
            }
        }
    }

    [Fact]
    public void Convolution_IsDeterministic()
    {
        const int width = 20;
        const int height = 14;
        var source = BuildEdge(width, height);
        var first = new byte[source.Length];
        var second = new byte[source.Length];

        Assert.True(ImageOps.GaussianBlur(new ImageView(source, width, height, width * 4, PixelFormat.Rgba32), first, width * 4, new GaussianBlurOptions { Sigma = 2.5 }, out var error), error.ToString());
        Assert.True(ImageOps.GaussianBlur(new ImageView(source, width, height, width * 4, PixelFormat.Rgba32), second, width * 4, new GaussianBlurOptions { Sigma = 2.5 }, out error), error.ToString());
        Assert.Equal(first, second);

        Assert.True(ImageOps.UnsharpMask(new ImageView(source, width, height, width * 4, PixelFormat.Rgba32), first, width * 4, new UnsharpMaskOptions { Sigma = 2.5, Amount = 80 }, out error), error.ToString());
        Assert.True(ImageOps.UnsharpMask(new ImageView(source, width, height, width * 4, PixelFormat.Rgba32), second, width * 4, new UnsharpMaskOptions { Sigma = 2.5, Amount = 80 }, out error), error.ToString());
        Assert.Equal(first, second);
    }

    [Theory]
    [InlineData(PixelFormat.Bgra32)]
    [InlineData(PixelFormat.Rgb24)]
    [InlineData(PixelFormat.Gray8)]
    public void GaussianBlur_WorksOnAllLayouts(PixelFormat format)
    {
        const int width = 12;
        const int height = 10;
        var bpp = format switch
        {
            PixelFormat.Rgba32 or PixelFormat.Bgra32 => 4,
            PixelFormat.Rgb24 or PixelFormat.Bgr24 => 3,
            _ => 1,
        };

        var packed = new byte[width * height * bpp];
        for (var i = 0; i < packed.Length; i++) packed[i] = 100;

        var destination = new byte[packed.Length];
        Assert.True(ImageOps.GaussianBlur(new ImageView(packed, width, height, width * bpp, format), destination, width * bpp, new GaussianBlurOptions { Sigma = 2.0 }, out var error), error.ToString());

        // 常量图在任何布局下都应保持不变（含 alpha 通道）。
        for (var i = 0; i < destination.Length; i++) Assert.InRange(destination[i], 99, 101);
    }
}
