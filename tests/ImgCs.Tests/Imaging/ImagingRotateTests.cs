// 任意角度旋转测试：0° 恒等、90° 与 Transform 一致、外接框、框外透明、确定性与错误路径。
using ImgCs.Imaging;
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Imaging")]
[Trait("Category", "imaging")]
public class ImagingRotateTests
{
    [Fact]
    public void AngleZero_IsIdentity()
    {
        const int width = 5;
        const int height = 4;
        var source = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 11);
        var destination = new byte[width * height * 4];
        Assert.True(ImageOps.Rotate(new ImageView(source, width, height, width * 4), destination, width * 4, new RotateOptions { AngleDegrees = 0 }, out var dw, out var dh, out var error), error.ToString());
        Assert.Equal(width, dw);
        Assert.Equal(height, dh);
        Assert.Equal(source, destination);
    }

    [Fact]
    public void Rotate90_Nearest_MatchesTransform()
    {
        const int width = 5;
        const int height = 3;
        var source = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 13);

        var transformed = new byte[height * width * 4];
        Assert.True(ImageOps.Transform(new ImageView(source, width, height, width * 4), transformed, height * 4, new TransformOptions { RotateDegrees = 90 }, out var tw, out var th, out var transformError), transformError.ToString());

        var rotated = new byte[height * width * 4];
        Assert.True(ImageOps.Rotate(new ImageView(source, width, height, width * 4), rotated, height * 4, new RotateOptions { AngleDegrees = 90, Resampler = ResamplerKind.Nearest }, out var rw, out var rh, out var error), error.ToString());

        Assert.Equal(tw, rw);
        Assert.Equal(th, rh);
        var diff = -1;
        for (var i = 0; i < transformed.Length; i++)
        {
            if (transformed[i] != rotated[i]) { diff = i; break; }
        }

        Assert.True(diff < 0, $"首个差异 index={diff}（{tw}x{th}）transform={transformed[Math.Max(diff, 0)]} rotate={rotated[Math.Max(diff, 0)]}");
    }

    [Theory]
    [InlineData(4, 2, 90, 2, 4)]
    [InlineData(5, 3, 180, 5, 3)]
    [InlineData(6, 6, 0, 6, 6)]
    public void GetRotateSize_ExpectedBoundingBox(int width, int height, double angle, int expectedWidth, int expectedHeight)
    {
        Assert.True(ImageOps.GetRotateSize(width, height, new RotateOptions { AngleDegrees = angle }, out var dw, out var dh, out var error), error.ToString());
        Assert.Equal(expectedWidth, dw);
        Assert.Equal(expectedHeight, dh);
    }

    [Fact]
    public void Rotate45_KeepsInteriorConstantAndCornersTransparent()
    {
        const int size = 12;
        var source = BuildSolid(size, size, 40, 60, 80);
        Assert.True(ImageOps.GetRotateSize(size, size, new RotateOptions { AngleDegrees = 45 }, out var dw, out var dh, out var error), error.ToString());
        Assert.True(dw > size && dh > size);

        var destination = new byte[dw * dh * 4];
        Assert.True(ImageOps.Rotate(new ImageView(source, size, size, size * 4), destination, dw * 4, new RotateOptions { AngleDegrees = 45 }, out _, out _, out error), error.ToString());

        var center = ((dh / 2) * dw + dw / 2) * 4;
        Assert.Equal(40, destination[center]);
        Assert.Equal(60, destination[center + 1]);
        Assert.Equal(80, destination[center + 2]);
        Assert.Equal(255, destination[center + 3]);

        // 外接框四角在源矩形之外，应为全透明。
        Assert.Equal(0, destination[(0 * dw + 0) * 4 + 3]);
        Assert.Equal(0, destination[(0 * dw + (dw - 1)) * 4 + 3]);
    }

    [Fact]
    public void Rotate_IsDeterministic()
    {
        const int width = 9;
        const int height = 7;
        var source = TestCorpus.Build(TestCorpusProfile.MixedPanels, width, height, 17);
        Assert.True(ImageOps.GetRotateSize(width, height, new RotateOptions { AngleDegrees = 33 }, out var dw, out var dh, out var error), error.ToString());
        var first = new byte[dw * dh * 4];
        var second = new byte[dw * dh * 4];
        var options = new RotateOptions { AngleDegrees = 33 };
        Assert.True(ImageOps.Rotate(new ImageView(source, width, height, width * 4), first, dw * 4, options, out _, out _, out error), error.ToString());
        Assert.True(ImageOps.Rotate(new ImageView(source, width, height, width * 4), second, dw * 4, options, out _, out _, out error), error.ToString());
        Assert.Equal(first, second);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(361.0)]
    public void InvalidAngle_IsInvalidArgument(double angle)
    {
        Assert.False(ImageOps.GetRotateSize(4, 4, new RotateOptions { AngleDegrees = angle }, out _, out _, out var error));
        Assert.Equal(ProcessingError.InvalidArgument, error);
    }

    [Fact]
    public void UnsupportedResampler_IsUnsupportedFeature()
    {
        const int size = 8;
        var source = BuildSolid(size, size, 10, 20, 30);
        Assert.True(ImageOps.GetRotateSize(size, size, new RotateOptions { AngleDegrees = 30 }, out var dw, out var dh, out var error), error.ToString());
        var destination = new byte[dw * dh * 4];
        Assert.False(ImageOps.Rotate(new ImageView(source, size, size, size * 4), destination, dw * 4, new RotateOptions { AngleDegrees = 30, Resampler = ResamplerKind.Lanczos3 }, out _, out _, out error));
        Assert.Equal(ProcessingError.UnsupportedFeature, error);
    }

    private static byte[] BuildSolid(int width, int height, byte r, byte g, byte b)
    {
        var rgba = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            rgba[i * 4] = r;
            rgba[i * 4 + 1] = g;
            rgba[i * 4 + 2] = b;
            rgba[i * 4 + 3] = 255;
        }

        return rgba;
    }
}
