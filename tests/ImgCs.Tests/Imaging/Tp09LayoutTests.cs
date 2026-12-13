// TP09（P0-G10/G11、T-G10/T-G11、P2-G11）：Imaging 布局判定层三布局对拍。
using ImgCs.Imaging;
using ImgCs.Primitives.Pixels;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Imaging")]
public class Tp09LayoutTests
{
    private const int Width = 8;
    private const int Height = 6;

    [Theory]
    [InlineData(PixelFormat.Rgb24, 3)]
    [InlineData(PixelFormat.Bgr24, 3)]
    [InlineData(PixelFormat.Gray8, 1)]
    public void ResizeToMode_Crop_NonRgbaLayout_PixelsMatchReference(PixelFormat format, int bpp)
    {
        var source = BuildSource(bpp);
        var view = new ImageView(source, Width, Height, Width * bpp, format);
        var destination = new byte[4 * 4 * bpp];

        Assert.True(
            ImageOps.ResizeToMode(view, destination, 4, 4, 4 * bpp, ResizeMode.Crop, ResizeOptions.Default, out var dw, out var dh, out var error),
            error.ToString());
        Assert.Equal(4, dw);
        Assert.Equal(4, dh);

        // 期望：手工按同一等比居中裁剪取源像素（Stretch 到同尺寸为恒等映射的最近邻中心裁剪等价于直接拷贝中央区域）。
        // ResizeOptions.Default 为 Lanczos3；裁剪后宽高比 1:1，源 8x6 裁 6x6 中央再缩 4x4。
        // 此处只需锁定无错位：输出与手动中央裁剪（最近邻语义在整除处一致）逐像素接近——
        // 严格对拍用 Stretch 同路径与 Crop 路径在等比时应一致的性质替代：
        var stretchDest = new byte[4 * 4 * bpp];
        var cropWidth = 6;
        var cropHeight = 6;
        var cropX = (Width - cropWidth) / 2;
        var cropY = (Height - cropHeight) / 2;
        var cropped = new byte[cropWidth * cropHeight * bpp];
        for (var y = 0; y < cropHeight; y++)
        for (var x = 0; x < cropWidth; x++)
        {
            var srcOffset = ((cropY + y) * Width + (cropX + x)) * bpp;
            var dstOffset = (y * cropWidth + x) * bpp;
            source.AsSpan(srcOffset, bpp).CopyTo(cropped.AsSpan(dstOffset, bpp));
        }

        Assert.True(
            ImageOps.Resize(new ImageView(cropped, cropWidth, cropHeight, cropWidth * bpp, format), stretchDest, 4, 4, 4 * bpp, ResizeOptions.Default, out error),
            error.ToString());
        Assert.Equal(stretchDest, destination);
    }

    [Theory]
    [InlineData(PixelFormat.Rgb24, 3)]
    [InlineData(PixelFormat.Bgr24, 3)]
    [InlineData(PixelFormat.Gray8, 1)]
    public void ResizeToMode_Fit_NonRgbaLayout_FillsTargetAndCenters(PixelFormat format, int bpp)
    {
        var source = BuildSource(bpp);
        var view = new ImageView(source, Width, Height, Width * bpp, format);
        var destination = new byte[5 * 5 * bpp];
        Array.Fill(destination, (byte)0xEE);

        Assert.True(
            ImageOps.ResizeToMode(view, destination, 5, 5, 5 * bpp, ResizeMode.Fit, ResizeOptions.Default, out _, out _, out var error),
            error.ToString());
        // Fit 几何：源 8x6 到 5x5，scale=min(5/8,5/6)=0.625，fit=5x4（Round 3.75→4），
        // 居中偏移 (5-5)/2=0、(5-4)/2=0，fit 覆盖第 0..3 行，第 4 行（末行）为留白清零行。
        var padRow = destination.AsSpan(4 * 5 * bpp, 5 * bpp);
        for (var x = 0; x < padRow.Length; x++)
        {
            Assert.Equal(0, padRow[x]);
        }

        Assert.DoesNotContain((byte)0xEE, destination);
    }

    [Theory]
    [InlineData(PixelFormat.Rgb24, 3)]
    [InlineData(PixelFormat.Bgr24, 3)]
    [InlineData(PixelFormat.Gray8, 1)]
    public void ResizeToMode_Fill_NonRgbaLayout_UsesSourceBpp(PixelFormat format, int bpp)
    {
        // TP14：Fill 中间缓冲须按源布局 bpp 分配。旧实现固定按 RGBA 四字节，
        // 会给非 RGBA 源分配过宽步长并以错误格式裁剪，产物错位或越界失败。
        var source = BuildSource(bpp);
        var view = new ImageView(source, Width, Height, Width * bpp, format);
        var destination = new byte[5 * 5 * bpp];
        Array.Fill(destination, (byte)0xEE);

        Assert.True(
            ImageOps.ResizeToMode(view, destination, 5, 5, 5 * bpp, ResizeMode.Fill, ResizeOptions.Default, out var dw, out var dh, out var error),
            error.ToString());
        Assert.Equal(5, dw);
        Assert.Equal(5, dh);
        Assert.DoesNotContain((byte)0xEE, destination);
    }

    [Fact]
    public void UnsharpMask_Gray8_SingleChannel()
    {
        const int width = 5;
        const int height = 5;
        var source = new byte[width * height];
        for (var i = 0; i < source.Length; i++) source[i] = (byte)(40 + i * 3);
        var destination = new byte[width * height];
        var image = new ImageView(source, width, height, width, PixelFormat.Gray8);
        var mask = new UnsharpMaskOptions { Sigma = 1.5, Amount = 100, Threshold = 0 };

        Assert.True(ImageOps.UnsharpMask(image, destination, width, mask, out var error), error.ToString());
        Assert.Equal(source.Length, destination.Length);
    }

    [Fact]
    public void Blend_SourceOverAlpha_200And100()
    {
        // T-G11 数值锁定：base alpha=100、top alpha=200、opacity=100% 时
        // source-over 输出 alpha = 200 + 100*(255-200)/255 ≈ 222。
        var layout = PixelFormatInfo.Describe(PixelFormat.Rgba32);
        var basePixels = new byte[] { 100, 100, 100, 100 };
        var topPixels = new byte[] { 200, 200, 200, 200 };
        var destination = new byte[4];

        Compositing.Blend(basePixels, 4, topPixels, 4, destination, 4, 1, 1, BlendMode.Normal, 100, layout, layout);
        // source-over 整数公式（截断）：200 + 100*55/255 = 221（222 为四舍五入值，方案 §5.1 以 222 为约数口径）。
        Assert.Equal(221, destination[3]);
    }

    private static byte[] BuildSource(int bpp)
    {
        var source = new byte[Width * Height * bpp];
        for (var y = 0; y < Height; y++)
        for (var x = 0; x < Width; x++)
        {
            var offset = (y * Width + x) * bpp;
            for (var c = 0; c < bpp; c++)
            {
                source[offset + c] = (byte)(10 + x * 7 + y * 13 + c * 31);
            }
        }

        return source;
    }
}
