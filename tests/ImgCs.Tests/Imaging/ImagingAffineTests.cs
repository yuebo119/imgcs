// 仿射变换测试：恒等、缩放、90° 与 Transform 一致、外接框、奇异矩阵与错误路径。
using ImgCs.Imaging;
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Imaging")]
[Trait("Category", "imaging")]
public class ImagingAffineTests
{
    [Fact]
    public void Default_IsIdentity()
    {
        const int width = 6;
        const int height = 4;
        var source = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 23);
        var destination = new byte[width * height * 4];
        Assert.True(ImageOps.Affine(new ImageView(source, width, height, width * 4), destination, width * 4, AffineOptions.Default, out var dw, out var dh, out var error), error.ToString());
        Assert.Equal(width, dw);
        Assert.Equal(height, dh);
        Assert.Equal(source, destination);
    }

    [Fact]
    public void Scale2_Nearest_MapsEvenPixels()
    {
        const int width = 3;
        const int height = 2;
        var source = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 29);
        var options = new AffineOptions { M11 = 2, M22 = 2, Resampler = ResamplerKind.Nearest };
        Assert.True(ImageOps.GetAffineSize(width, height, options, out var dw, out var dh, out var error), error.ToString());
        Assert.Equal(width * 2 - 1, dw);
        Assert.Equal(height * 2 - 1, dh);

        var destination = new byte[dw * dh * 4];
        Assert.True(ImageOps.Affine(new ImageView(source, width, height, width * 4), destination, dw * 4, options, out _, out _, out error), error.ToString());
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var s = (y * width + x) * 4;
                var d = ((y * 2) * dw + x * 2) * 4;
                Assert.Equal(source[s], destination[d]);
                Assert.Equal(source[s + 1], destination[d + 1]);
                Assert.Equal(source[s + 2], destination[d + 2]);
                Assert.Equal(source[s + 3], destination[d + 3]);
            }
        }
    }

    [Fact]
    public void Rotate90Matrix_MatchesTransform()
    {
        const int width = 5;
        const int height = 3;
        var source = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 31);

        var transformed = new byte[height * width * 4];
        Assert.True(ImageOps.Transform(new ImageView(source, width, height, width * 4), transformed, height * 4, new TransformOptions { RotateDegrees = 90 }, out var tw, out var th, out var transformError), transformError.ToString());

        var options = new AffineOptions { M11 = 0, M12 = -1, M21 = 1, M22 = 0, Resampler = ResamplerKind.Nearest };
        var rotated = new byte[height * width * 4];
        Assert.True(ImageOps.Affine(new ImageView(source, width, height, width * 4), rotated, height * 4, options, out var rw, out var rh, out var error), error.ToString());

        Assert.Equal(tw, rw);
        Assert.Equal(th, rh);
        Assert.Equal(transformed, rotated);
    }

    [Fact]
    public void Shear_ExpandsBoundingBox()
    {
        const int width = 8;
        const int height = 5;
        var options = new AffineOptions { M12 = 0.5 };
        Assert.True(ImageOps.GetAffineSize(width, height, options, out var dw, out var dh, out var error), error.ToString());
        Assert.True(dw > width);
        Assert.Equal(height, dh);
    }

    [Fact]
    public void SingularMatrix_IsInvalidArgument()
    {
        Assert.False(ImageOps.GetAffineSize(4, 4, new AffineOptions { M11 = 1, M12 = 2, M21 = 2, M22 = 4 }, out _, out _, out var error));
        Assert.Equal(ProcessingError.InvalidArgument, error);
    }

    [Fact]
    public void UnsupportedResampler_IsUnsupportedFeature()
    {
        const int size = 8;
        var source = TestCorpus.Build(TestCorpusProfile.PhotoLike, size, size, 37);
        var options = new AffineOptions { M11 = 2, M22 = 2, Resampler = ResamplerKind.Lanczos3 };
        Assert.True(ImageOps.GetAffineSize(size, size, options, out var dw, out var dh, out var error), error.ToString());
        var destination = new byte[dw * dh * 4];
        Assert.False(ImageOps.Affine(new ImageView(source, size, size, size * 4), destination, dw * 4, options, out _, out _, out error));
        Assert.Equal(ProcessingError.UnsupportedFeature, error);
    }

    [Fact]
    public void Affine_IsDeterministic()
    {
        const int width = 9;
        const int height = 7;
        var source = TestCorpus.Build(TestCorpusProfile.MixedPanels, width, height, 41);
        var options = new AffineOptions { M11 = 1.3, M12 = 0.2, M21 = -0.1, M22 = 1.1 };
        Assert.True(ImageOps.GetAffineSize(width, height, options, out var dw, out var dh, out var error), error.ToString());
        var first = new byte[dw * dh * 4];
        var second = new byte[dw * dh * 4];
        Assert.True(ImageOps.Affine(new ImageView(source, width, height, width * 4), first, dw * 4, options, out _, out _, out error), error.ToString());
        Assert.True(ImageOps.Affine(new ImageView(source, width, height, width * 4), second, dw * 4, options, out _, out _, out error), error.ToString());
        Assert.Equal(first, second);
    }
}
