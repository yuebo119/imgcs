// 组合滤镜测试（ADR-017 档三）：Pixelate 块平均、Overlay 四种混合、Mask 遮罩。
using ImgCs.Imaging;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Imaging")]
[Trait("Category", "imaging")]
public class ImagingComposeTests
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

    [Fact]
    public void Pixelate_BlockSizeOne_IsIdentity()
    {
        const int width = 8;
        const int height = 6;
        var source = new byte[width * height * 4];
        for (var i = 0; i < source.Length; i++) source[i] = (byte)(i % 251);

        var destination = new byte[source.Length];
        Assert.True(ImageOps.Pixelate(new ImageView(source, width, height, width * 4, PixelFormat.Rgba32), destination, width * 4, new PixelateOptions { BlockSize = 1 }, out var error), error.ToString());
        Assert.Equal(source, destination);
    }

    [Fact]
    public void Pixelate_AveragesWithinBlock()
    {
        // 4×4 图，块 2×2，四个块各取到固定平均值。
        const int width = 4;
        const int height = 4;
        var source = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var p = (y * width + x) * 4;
                // 左上块全 0，右上块全 100，左下块全 200，右下块全 255。
                var value = (byte)((x < 2 ? 0 : 100) + (y < 2 ? 0 : 100) + (x >= 2 && y >= 2 ? 55 : 0));
                source[p] = value;
                source[p + 1] = value;
                source[p + 2] = value;
                source[p + 3] = 255;
            }
        }

        var destination = new byte[source.Length];
        Assert.True(ImageOps.Pixelate(new ImageView(source, width, height, width * 4, PixelFormat.Rgba32), destination, width * 4, new PixelateOptions { BlockSize = 2 }, out var error), error.ToString());

        // 每块内四像素应相同（块平均）。
        for (var blockY = 0; blockY < height; blockY += 2)
        {
            for (var blockX = 0; blockX < width; blockX += 2)
            {
                var first = destination[(blockY * width + blockX) * 4];
                Assert.Equal(first, destination[(blockY * width + blockX + 1) * 4]);
                Assert.Equal(first, destination[((blockY + 1) * width + blockX) * 4]);
                Assert.Equal(first, destination[((blockY + 1) * width + blockX + 1) * 4]);
            }
        }
    }

    [Fact]
    public void Overlay_Normal_FullOpacity_ReplacesBase()
    {
        const int size = 4;
        var baseLayer = BuildSolid(size, size, 10, 20, 30);
        var topLayer = BuildSolid(size, size, 200, 100, 50);
        var destination = new byte[baseLayer.Length];
        Assert.True(ImageOps.Overlay(new ImageView(baseLayer, size, size, size * 4, PixelFormat.Rgba32), topLayer, size * 4, destination, size * 4, new OverlayOptions { Mode = BlendMode.Normal }, out var error), error.ToString());
        Assert.Equal(topLayer, destination);
    }

    [Fact]
    public void Overlay_ZeroOpacity_KeepsBase()
    {
        const int size = 4;
        var baseLayer = BuildSolid(size, size, 10, 20, 30);
        var topLayer = BuildSolid(size, size, 200, 100, 50);
        var destination = new byte[baseLayer.Length];
        Assert.True(ImageOps.Overlay(new ImageView(baseLayer, size, size, size * 4, PixelFormat.Rgba32), topLayer, size * 4, destination, size * 4, new OverlayOptions { Mode = BlendMode.Normal, Opacity = 0 }, out var error), error.ToString());
        Assert.Equal(baseLayer, destination);
    }

    [Fact]
    public void Overlay_Multiply_Darkens()
    {
        var baseLayer = BuildSolid(1, 1, 200, 200, 200);
        var topLayer = BuildSolid(1, 1, 128, 128, 128);
        var destination = new byte[4];
        Assert.True(ImageOps.Overlay(new ImageView(baseLayer, 1, 1, 4, PixelFormat.Rgba32), topLayer, 4, destination, 4, new OverlayOptions { Mode = BlendMode.Multiply }, out var error), error.ToString());
        // 200 × 128 / 255 ≈ 100。
        Assert.InRange(destination[0], 98, 102);
    }

    [Fact]
    public void Overlay_Screen_Brightens()
    {
        var baseLayer = BuildSolid(1, 1, 200, 200, 200);
        var topLayer = BuildSolid(1, 1, 128, 128, 128);
        var destination = new byte[4];
        Assert.True(ImageOps.Overlay(new ImageView(baseLayer, 1, 1, 4, PixelFormat.Rgba32), topLayer, 4, destination, 4, new OverlayOptions { Mode = BlendMode.Screen }, out var error), error.ToString());
        // 255 − (55×127)/255 ≈ 228。
        Assert.InRange(destination[0], 225, 231);
    }

    [Fact]
    public void Overlay_TransparentTop_KeepsBase()
    {
        var baseLayer = BuildSolid(1, 1, 10, 20, 30);
        var topLayer = BuildSolid(1, 1, 200, 100, 50, a: 0);
        var destination = new byte[4];
        Assert.True(ImageOps.Overlay(new ImageView(baseLayer, 1, 1, 4, PixelFormat.Rgba32), topLayer, 4, destination, 4, new OverlayOptions { Mode = BlendMode.Normal }, out var error), error.ToString());
        Assert.Equal(baseLayer, destination);
    }

    [Fact]
    public void Mask_BlackMask_KeepsSource()
    {
        const int size = 3;
        var baseLayer = BuildSolid(size, size, 40, 80, 120);
        var blackMask = BuildSolid(size, size, 0, 0, 0);
        var destination = new byte[baseLayer.Length];
        Assert.True(ImageOps.Mask(new ImageView(baseLayer, size, size, size * 4, PixelFormat.Rgba32), blackMask, size * 4, destination, size * 4, new MaskOptions { Source = MaskSource.Luminance }, out var error), error.ToString());
        Assert.Equal(baseLayer, destination);
    }

    [Fact]
    public void Mask_WhiteMask_ShowsMaskLayer()
    {
        const int size = 3;
        var baseLayer = BuildSolid(size, size, 40, 80, 120);
        var whiteMask = BuildSolid(size, size, 255, 255, 255);
        var destination = new byte[baseLayer.Length];
        Assert.True(ImageOps.Mask(new ImageView(baseLayer, size, size, size * 4, PixelFormat.Rgba32), whiteMask, size * 4, destination, size * 4, new MaskOptions { Source = MaskSource.Luminance }, out var error), error.ToString());
        for (var i = 0; i < size * size; i++)
        {
            Assert.Equal(255, destination[i * 4]);
            Assert.Equal(255, destination[i * 4 + 1]);
            Assert.Equal(255, destination[i * 4 + 2]);
        }
    }

    [Fact]
    public void Mask_AlphaSource_UsesAlphaChannel()
    {
        var baseLayer = BuildSolid(1, 1, 100, 100, 100);
        var maskLayer = BuildSolid(1, 1, 200, 200, 200, a: 0);
        var destination = new byte[4];
        Assert.True(ImageOps.Mask(new ImageView(baseLayer, 1, 1, 4, PixelFormat.Rgba32), maskLayer, 4, destination, 4, new MaskOptions { Source = MaskSource.Alpha }, out var error), error.ToString());
        // alpha 0 的遮罩 => 完全透明，保留 source。
        Assert.Equal(100, destination[0]);
    }

    [Fact]
    public void Overlay_MismatchedOverlayLength_IsDestinationTooSmall()
    {
        const int size = 4;
        var baseLayer = BuildSolid(size, size, 10, 20, 30);
        var shortOverlay = new byte[size * 4]; // 只有一行
        var destination = new byte[baseLayer.Length];
        Assert.False(ImageOps.Overlay(new ImageView(baseLayer, size, size, size * 4, PixelFormat.Rgba32), shortOverlay, size * 4, destination, size * 4, OverlayOptions.Default, out var error));
        Assert.Equal(ProcessingError.DestinationTooSmall, error);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(257)]
    public void Pixelate_BlockSizeOutOfRange_IsInvalidArgument(int blockSize)
    {
        var source = BuildSolid(4, 4, 10, 20, 30);
        var destination = new byte[source.Length];
        Assert.False(ImageOps.Pixelate(new ImageView(source, 4, 4, 16, PixelFormat.Rgba32), destination, 16, new PixelateOptions { BlockSize = blockSize }, out var error));
        Assert.Equal(ProcessingError.InvalidArgument, error);
    }

    [Theory]
    [InlineData(101)]
    [InlineData(-1)]
    public void Overlay_OpacityOutOfRange_IsInvalidArgument(int opacity)
    {
        var source = BuildSolid(4, 4, 10, 20, 30);
        var destination = new byte[source.Length];
        Assert.False(ImageOps.Overlay(new ImageView(source, 4, 4, 16, PixelFormat.Rgba32), source, 16, destination, 16, new OverlayOptions { Opacity = opacity }, out var error));
        Assert.Equal(ProcessingError.InvalidArgument, error);
    }

    [Fact]
    public void Mask_AlphaSource_OnAlphaLessLayout_IsUnsupported()
    {
        const int size = 4;
        var source = new byte[size * size * 3];
        var destination = new byte[source.Length];
        Assert.False(ImageOps.Mask(new ImageView(source, size, size, size * 3, PixelFormat.Rgb24), source, size * 3, destination, size * 3, new MaskOptions { Source = MaskSource.Alpha }, out var error));
        Assert.Equal(ProcessingError.UnsupportedFeature, error);
    }

    [Fact]
    public void Compose_IsDeterministic()
    {
        const int size = 8;
        var baseLayer = new byte[size * size * 4];
        var topLayer = new byte[size * size * 4];
        for (var i = 0; i < baseLayer.Length; i++)
        {
            baseLayer[i] = (byte)(i * 3 % 251);
            topLayer[i] = (byte)(i * 7 % 241);
        }

        var first = new byte[baseLayer.Length];
        var second = new byte[baseLayer.Length];

        Assert.True(ImageOps.Overlay(new ImageView(baseLayer, size, size, size * 4, PixelFormat.Rgba32), topLayer, size * 4, first, size * 4, new OverlayOptions { Mode = BlendMode.Overlay, Opacity = 70 }, out var error), error.ToString());
        Assert.True(ImageOps.Overlay(new ImageView(baseLayer, size, size, size * 4, PixelFormat.Rgba32), topLayer, size * 4, second, size * 4, new OverlayOptions { Mode = BlendMode.Overlay, Opacity = 70 }, out error), error.ToString());
        Assert.Equal(first, second);

        Assert.True(ImageOps.Pixelate(new ImageView(baseLayer, size, size, size * 4, PixelFormat.Rgba32), first, size * 4, new PixelateOptions { BlockSize = 3 }, out error), error.ToString());
        Assert.True(ImageOps.Pixelate(new ImageView(baseLayer, size, size, size * 4, PixelFormat.Rgba32), second, size * 4, new PixelateOptions { BlockSize = 3 }, out error), error.ToString());
        Assert.Equal(first, second);
    }

    [Fact]
    public void Pixelate_WorksOnGray8()
    {
        const int size = 8;
        var source = new byte[size * size];
        for (var i = 0; i < source.Length; i++) source[i] = (byte)(i % 256);

        var destination = new byte[source.Length];
        Assert.True(ImageOps.Pixelate(new ImageView(source, size, size, size, PixelFormat.Gray8), destination, size, new PixelateOptions { BlockSize = 4 }, out var error), error.ToString());

        // 每 4×4 块内灰度值应相同。
        for (var blockY = 0; blockY < size; blockY += 4)
        {
            for (var blockX = 0; blockX < size; blockX += 4)
            {
                var expected = destination[blockY * size + blockX];
                for (var y = blockY; y < blockY + 4; y++)
                {
                    for (var x = blockX; x < blockX + 4; x++)
                    {
                        Assert.Equal(expected, destination[y * size + x]);
                    }
                }
            }
        }
    }
}
