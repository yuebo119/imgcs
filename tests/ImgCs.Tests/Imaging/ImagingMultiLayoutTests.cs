// 多布局滤镜测试（ADR-017）：5 种像素布局下滤镜行为与 RGBA8 参考一致，不支持项返回 UnsupportedFeature。
using ImgCs.Imaging;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Imaging")]
[Trait("Category", "imaging")]
public class ImagingMultiLayoutTests
{
    private const int Width = 4;
    private const int Height = 3;

    /// <summary>构造 RGBA8 源，再按目标布局打包成对应字节序。</summary>
    private static (byte[] Rgba, byte[] Packed) BuildPair(PixelFormat format, byte seed = 7)
    {
        var rgba = new byte[Width * Height * 4];
        for (var i = 0; i < Width * Height; i++)
        {
            rgba[i * 4] = (byte)(seed + i * 3);
            rgba[i * 4 + 1] = (byte)(seed + i * 5 + 20);
            rgba[i * 4 + 2] = (byte)(seed + i * 7 + 40);
            rgba[i * 4 + 3] = (byte)(200 - i);
        }

        var bpp = format switch
        {
            PixelFormat.Rgba32 or PixelFormat.Bgra32 => 4,
            PixelFormat.Rgb24 or PixelFormat.Bgr24 => 3,
            _ => 1,
        };

        var packed = new byte[Width * Height * bpp];
        for (var i = 0; i < Width * Height; i++)
        {
            var s = i * 4;
            var d = i * bpp;
            switch (format)
            {
                case PixelFormat.Rgba32:
                    packed[d] = rgba[s];
                    packed[d + 1] = rgba[s + 1];
                    packed[d + 2] = rgba[s + 2];
                    packed[d + 3] = rgba[s + 3];
                    break;
                case PixelFormat.Bgra32:
                    packed[d] = rgba[s + 2];
                    packed[d + 1] = rgba[s + 1];
                    packed[d + 2] = rgba[s];
                    packed[d + 3] = rgba[s + 3];
                    break;
                case PixelFormat.Rgb24:
                    packed[d] = rgba[s];
                    packed[d + 1] = rgba[s + 1];
                    packed[d + 2] = rgba[s + 2];
                    break;
                case PixelFormat.Bgr24:
                    packed[d] = rgba[s + 2];
                    packed[d + 1] = rgba[s + 1];
                    packed[d + 2] = rgba[s];
                    break;
                default:
                    // Gray8 用 BT.601 亮度。
                    packed[d] = (byte)((299 * rgba[s] + 587 * rgba[s + 1] + 114 * rgba[s + 2] + 500) / 1000);
                    break;
            }
        }

        return (rgba, packed);
    }

    private static int Bpp(PixelFormat format) => format switch
    {
        PixelFormat.Rgba32 or PixelFormat.Bgra32 => 4,
        PixelFormat.Rgb24 or PixelFormat.Bgr24 => 3,
        _ => 1,
    };

    /// <summary>把目标布局的结果解包回 RGBA8，便于与 RGBA8 参考结果逐通道比对。</summary>
    private static byte[] Unpack(byte[] packed, PixelFormat format)
    {
        var rgba = new byte[Width * Height * 4];
        var bpp = Bpp(format);
        for (var i = 0; i < Width * Height; i++)
        {
            var s = i * bpp;
            var d = i * 4;
            switch (format)
            {
                case PixelFormat.Rgba32:
                    rgba[d] = packed[s];
                    rgba[d + 1] = packed[s + 1];
                    rgba[d + 2] = packed[s + 2];
                    rgba[d + 3] = packed[s + 3];
                    break;
                case PixelFormat.Bgra32:
                    rgba[d] = packed[s + 2];
                    rgba[d + 1] = packed[s + 1];
                    rgba[d + 2] = packed[s];
                    rgba[d + 3] = packed[s + 3];
                    break;
                case PixelFormat.Rgb24:
                    rgba[d] = packed[s];
                    rgba[d + 1] = packed[s + 1];
                    rgba[d + 2] = packed[s + 2];
                    rgba[d + 3] = 255;
                    break;
                case PixelFormat.Bgr24:
                    rgba[d] = packed[s + 2];
                    rgba[d + 1] = packed[s + 1];
                    rgba[d + 2] = packed[s];
                    rgba[d + 3] = 255;
                    break;
                default:
                    rgba[d] = packed[s];
                    rgba[d + 1] = packed[s];
                    rgba[d + 2] = packed[s];
                    rgba[d + 3] = 255;
                    break;
            }
        }

        return rgba;
    }

    [Theory]
    [InlineData(PixelFormat.Bgra32)]
    [InlineData(PixelFormat.Rgb24)]
    [InlineData(PixelFormat.Bgr24)]
    public void Invert_MatchesRgba32Reference(PixelFormat format)
    {
        var (rgba, packed) = BuildPair(format);
        var bpp = Bpp(format);

        var expected = new byte[rgba.Length];
        Assert.True(ImageOps.Invert(new ImageView(rgba, Width, Height, Width * 4, PixelFormat.Rgba32), expected, Width * 4, out var error), error.ToString());

        var actual = new byte[packed.Length];
        Assert.True(ImageOps.Invert(new ImageView(packed, Width, Height, Width * bpp, format), actual, Width * bpp, out error), error.ToString());

        var unpacked = Unpack(actual, format);
        for (var i = 0; i < Width * Height; i++)
        {
            var p = i * 4;
            Assert.Equal(expected[p], unpacked[p]);
            Assert.Equal(expected[p + 1], unpacked[p + 1]);
            Assert.Equal(expected[p + 2], unpacked[p + 2]);
        }
    }

    [Fact]
    public void Invert_OnGray8_FlipsSingleChannel()
    {
        // 灰度布局没有 RGB 三通道，Invert 对单通道值取反（与 RGBA 对 R 通道取反语义不同）。
        var (_, packed) = BuildPair(PixelFormat.Gray8);
        var destination = new byte[packed.Length];
        Assert.True(ImageOps.Invert(new ImageView(packed, Width, Height, Width, PixelFormat.Gray8), destination, Width, out var error), error.ToString());
        for (var i = 0; i < Width * Height; i++)
        {
            Assert.Equal(255 - packed[i], destination[i]);
        }
    }

    [Theory]
    [InlineData(PixelFormat.Bgra32)]
    [InlineData(PixelFormat.Rgb24)]
    [InlineData(PixelFormat.Gray8)]
    public void Grayscale_MatchesRgba32Reference(PixelFormat format)
    {
        var (rgba, packed) = BuildPair(format);
        var bpp = Bpp(format);

        var expected = new byte[rgba.Length];
        Assert.True(ImageOps.Grayscale(new ImageView(rgba, Width, Height, Width * 4, PixelFormat.Rgba32), expected, Width * 4, out var error), error.ToString());

        var actual = new byte[packed.Length];
        Assert.True(ImageOps.Grayscale(new ImageView(packed, Width, Height, Width * bpp, format), actual, Width * bpp, out error), error.ToString());

        var unpacked = Unpack(actual, format);
        for (var i = 0; i < Width * Height; i++)
        {
            Assert.Equal(expected[i * 4], unpacked[i * 4]);
        }
    }

    [Theory]
    [InlineData(PixelFormat.Rgba32)]
    [InlineData(PixelFormat.Bgra32)]
    public void Opacity_OnAlphaLayouts_ScalesAlpha(PixelFormat format)
    {
        var (_, packed) = BuildPair(format);
        var bpp = Bpp(format);
        var destination = new byte[packed.Length];
        Assert.True(ImageOps.Opacity(new ImageView(packed, Width, Height, Width * bpp, format), destination, Width * bpp, new OpacityOptions { Percent = 50 }, out var error), error.ToString());

        var alphaOffset = format == PixelFormat.Rgba32 ? 3 : 3;
        for (var i = 0; i < Width * Height; i++)
        {
            var original = packed[i * bpp + alphaOffset];
            Assert.Equal(original * 50 / 100, destination[i * bpp + alphaOffset]);
        }
    }

    [Theory]
    [InlineData(PixelFormat.Rgb24)]
    [InlineData(PixelFormat.Bgr24)]
    [InlineData(PixelFormat.Gray8)]
    public void Opacity_OnAlphaLessLayouts_IsUnsupported(PixelFormat format)
    {
        var (_, packed) = BuildPair(format);
        var bpp = Bpp(format);
        var destination = new byte[packed.Length];
        Assert.False(ImageOps.Opacity(new ImageView(packed, Width, Height, Width * bpp, format), destination, Width * bpp, new OpacityOptions { Percent = 50 }, out var error));
        Assert.Equal(ProcessingError.UnsupportedFeature, error);
    }

    [Theory]
    [InlineData(PixelFormat.Gray8)]
    public void ColorFilters_OnGray8_AreUnsupported(PixelFormat format)
    {
        var (_, packed) = BuildPair(format);
        var destination = new byte[packed.Length];

        Assert.False(ImageOps.Hue(new ImageView(packed, Width, Height, Width, format), destination, Width, new HueOptions { Degrees = 30 }, out var error));
        Assert.Equal(ProcessingError.UnsupportedFeature, error);

        Assert.False(ImageOps.Saturation(new ImageView(packed, Width, Height, Width, format), destination, Width, new SaturationOptions { Percent = 20 }, out error));
        Assert.Equal(ProcessingError.UnsupportedFeature, error);

        Assert.False(ImageOps.Sepia(new ImageView(packed, Width, Height, Width, format), destination, Width, out error));
        Assert.Equal(ProcessingError.UnsupportedFeature, error);

        Assert.False(ImageOps.Colorize(new ImageView(packed, Width, Height, Width, format), destination, Width, new ColorizeOptions { Hue = 100 }, out error));
        Assert.Equal(ProcessingError.UnsupportedFeature, error);

        Assert.False(ImageOps.ColorBalance(new ImageView(packed, Width, Height, Width, format), destination, Width, new ColorBalanceOptions { Red = 10 }, out error));
        Assert.Equal(ProcessingError.UnsupportedFeature, error);
    }

    [Fact]
    public void UnknownFormat_IsInvalidArgument()
    {
        var source = new byte[Width * Height * 4];
        var destination = new byte[source.Length];
        Assert.False(ImageOps.Invert(new ImageView(source, Width, Height, Width * 4, (PixelFormat)99), destination, Width * 4, out var error));
        Assert.Equal(ProcessingError.InvalidArgument, error);
    }

    [Fact]
    public void StrideSmallerThanBpp_IsInvalidArgument()
    {
        var (_, packed) = BuildPair(PixelFormat.Rgb24);
        var destination = new byte[packed.Length];
        // stride 小于 width*3 应被判非法。
        Assert.False(ImageOps.Invert(new ImageView(packed, Width, Height, Width * 3 - 1, PixelFormat.Rgb24), destination, Width * 3, out var error));
        Assert.Equal(ProcessingError.InvalidArgument, error);
    }

    [Theory]
    [InlineData(PixelFormat.Bgra32)]
    [InlineData(PixelFormat.Rgb24)]
    [InlineData(PixelFormat.Gray8)]
    public void DestinationTooSmall_IsReported(PixelFormat format)
    {
        var (_, packed) = BuildPair(format);
        var bpp = Bpp(format);
        var destination = new byte[packed.Length - 1];
        Assert.False(ImageOps.Invert(new ImageView(packed, Width, Height, Width * bpp, format), destination, Width * bpp, out var error));
        Assert.Equal(ProcessingError.DestinationTooSmall, error);
    }
}
