// IR-06 6c（ADR-035）：几何内核支持 5 种 8 位布局。非 RGBA 布局的缩放结果与
// 「同内容 RGBA + alpha=255」的对应通道逐字节一致。
using ImgCs.Imaging;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Imaging")]
public class ResizeLayoutTests
{
    private const int Width = 8;
    private const int Height = 6;

    public static TheoryData<PixelFormat> Layouts => new()
    {
        PixelFormat.Gray8,
        PixelFormat.Rgb24,
        PixelFormat.Bgr24,
    };

    [Theory]
    [MemberData(nameof(Layouts))]
    public void Resize_MatchesRgbaCounterpart(PixelFormat format)
    {
        var (source, rgba) = BuildPair(format);
        var bpp = format.GetBytesPerPixel();

        var resized = new byte[4 * 3 * bpp];
        var rgbaResized = new byte[4 * 3 * 4];
        var options = new ResizeOptions { Resampler = ResamplerKind.Bilinear };
        Assert.True(ImageOps.Resize(new ImageView(source, Width, Height, Width * bpp, format), resized, 4, 3, 4 * bpp, options, out var error), error.ToString());
        Assert.True(ImageOps.Resize(new ImageView(rgba, Width, Height, Width * 4), rgbaResized, 4, 3, 16, options, out var rgbaError), rgbaError.ToString());

        for (var i = 0; i < 4 * 3; i++)
        {
            switch (format)
            {
                case PixelFormat.Gray8:
                    Assert.Equal(rgbaResized[i * 4], resized[i]);
                    break;

                case PixelFormat.Rgb24:
                    Assert.Equal(rgbaResized[i * 4], resized[i * 3]);
                    Assert.Equal(rgbaResized[i * 4 + 1], resized[i * 3 + 1]);
                    Assert.Equal(rgbaResized[i * 4 + 2], resized[i * 3 + 2]);
                    break;

                case PixelFormat.Bgr24:
                    Assert.Equal(rgbaResized[i * 4 + 2], resized[i * 3]);
                    Assert.Equal(rgbaResized[i * 4 + 1], resized[i * 3 + 1]);
                    Assert.Equal(rgbaResized[i * 4], resized[i * 3 + 2]);
                    break;
            }
        }
    }

    [Fact]
    public void Nearest_NonRgbaLayout_KeepsPixels()
    {
        var (source, _) = BuildPair(PixelFormat.Rgb24);
        var destination = new byte[16 * 12 * 3];
        Assert.True(ImageOps.Resize(new ImageView(source, Width, Height, Width * 3, PixelFormat.Rgb24), destination, 16, 12, 48, new ResizeOptions { Resampler = ResamplerKind.Nearest }, out var error), error.ToString());

        for (var y = 0; y < 12; y++)
        {
            for (var x = 0; x < 16; x++)
            {
                var sourceOffset = ((y / 2) * Width + x / 2) * 3;
                var targetOffset = (y * 16 + x) * 3;
                Assert.Equal(source[sourceOffset], destination[targetOffset]);
                Assert.Equal(source[sourceOffset + 1], destination[targetOffset + 1]);
                Assert.Equal(source[sourceOffset + 2], destination[targetOffset + 2]);
            }
        }
    }

    [Fact]
    public void PremultiplyOnNonRgba_IsIgnored()
    {
        var (source, _) = BuildPair(PixelFormat.Rgb24);
        var plain = new byte[4 * 3 * 3];
        var premultiplied = new byte[4 * 3 * 3];
        Assert.True(ImageOps.Resize(new ImageView(source, Width, Height, Width * 3, PixelFormat.Rgb24), plain, 4, 3, 12, ResizeOptions.Default, out var e1), e1.ToString());
        Assert.True(ImageOps.Resize(new ImageView(source, Width, Height, Width * 3, PixelFormat.Rgb24), premultiplied, 4, 3, 12, new ResizeOptions { PremultiplyAlpha = true }, out var e2), e2.ToString());
        Assert.Equal(plain, premultiplied);
    }

    private static (byte[] Source, byte[] Rgba) BuildPair(PixelFormat format)
    {
        var bpp = format.GetBytesPerPixel();
        var source = new byte[Width * Height * bpp];
        var rgba = new byte[Width * Height * 4];
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                var r = (byte)(x * 30);
                var g = (byte)(y * 40);
                var b = (byte)((x + y) * 20);
                var index = y * Width + x;
                switch (format)
                {
                    case PixelFormat.Gray8:
                        var gray = (byte)((r + g + b) / 3);
                        source[index] = gray;
                        rgba[index * 4] = gray;
                        rgba[index * 4 + 1] = gray;
                        rgba[index * 4 + 2] = gray;
                        break;

                    case PixelFormat.Rgb24:
                        source[index * 3] = r;
                        source[index * 3 + 1] = g;
                        source[index * 3 + 2] = b;
                        rgba[index * 4] = r;
                        rgba[index * 4 + 1] = g;
                        rgba[index * 4 + 2] = b;
                        break;

                    case PixelFormat.Bgr24:
                        source[index * 3] = b;
                        source[index * 3 + 1] = g;
                        source[index * 3 + 2] = r;
                        rgba[index * 4] = r;
                        rgba[index * 4 + 1] = g;
                        rgba[index * 4 + 2] = b;
                        break;
                }

                rgba[index * 4 + 3] = 255;
            }
        }

        return (source, rgba);
    }
}
