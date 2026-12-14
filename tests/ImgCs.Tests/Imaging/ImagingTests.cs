using ImgCs.Imaging;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Imaging")]
[Trait("Category", "imaging")]
public class ImagingTests
{
    [Fact]
    public void Resize_SameSize_IsByteIdentical()
    {
        var source = BuildRgba(4, 3);
        var destination = new byte[source.Length];
        Assert.True(ImageOps.Resize(new ImageView(source, 4, 3, 16), destination, 4, 3, 16, ResizeOptions.Default, out var error), error.ToString());
        Assert.Equal(source, destination);
    }

    [Fact]
    public void Resize_NearestTwoX_DuplicatesPixels()
    {
        var source = BuildRgba(2, 2);
        var destination = new byte[4 * 4 * 4];
        Assert.True(ImageOps.Resize(new ImageView(source, 2, 2, 8), destination, 4, 4, 16, new ResizeOptions { Resampler = ResamplerKind.Nearest }, out var error), error.ToString());

        for (var y = 0; y < 4; y++)
        {
            for (var x = 0; x < 4; x++)
            {
                var sourceOffset = ((y / 2) * 2 + x / 2) * 4;
                var destinationOffset = (y * 4 + x) * 4;
                Assert.Equal(source[sourceOffset], destination[destinationOffset]);
                Assert.Equal(source[sourceOffset + 1], destination[destinationOffset + 1]);
                Assert.Equal(source[sourceOffset + 2], destination[destinationOffset + 2]);
                Assert.Equal(source[sourceOffset + 3], destination[destinationOffset + 3]);
            }
        }
    }

    [Theory]
    [InlineData(ResamplerKind.Bilinear)]
    [InlineData(ResamplerKind.Lanczos3)]
    [InlineData(ResamplerKind.Bicubic)]
    [InlineData(ResamplerKind.Lanczos2)]
    public void Resize_ConstantImage_StaysConstant(ResamplerKind kind)
    {
        var source = new byte[4 * 4 * 4];
        for (var i = 0; i < source.Length; i += 4)
        {
            source[i] = 10;
            source[i + 1] = 20;
            source[i + 2] = 30;
            source[i + 3] = 200;
        }

        var destination = new byte[7 * 5 * 4];
        Assert.True(ImageOps.Resize(new ImageView(source, 4, 4, 16), destination, 7, 5, 28, new ResizeOptions { Resampler = kind }, out var error), error.ToString());
        for (var i = 0; i < destination.Length; i += 4)
        {
            Assert.Equal(10, destination[i]);
            Assert.Equal(20, destination[i + 1]);
            Assert.Equal(30, destination[i + 2]);
            Assert.Equal(200, destination[i + 3]);
        }
    }

    [Theory]
    [InlineData(ResamplerKind.Bilinear)]
    [InlineData(ResamplerKind.Lanczos3)]
    [InlineData(ResamplerKind.Bicubic)]
    [InlineData(ResamplerKind.Lanczos2)]
    public void Resize_MatchesDoubleReference(ResamplerKind kind)
    {
        const int sw = 8, sh = 6, dw = 5, dh = 4;
        var source = BuildRgba(sw, sh);
        var destination = new byte[dw * dh * 4];
        Assert.True(ImageOps.Resize(new ImageView(source, sw, sh, sw * 4), destination, dw, dh, dw * 4, new ResizeOptions { Resampler = kind }, out var error), error.ToString());

        var reference = ReferenceResize(source, sw, sh, dw, dh, kind);
        var mse = 0.0;
        for (var i = 0; i < reference.Length; i++)
        {
            var difference = reference[i] - destination[i];
            mse += difference * difference;
        }

        mse /= reference.Length;
        var psnr = mse == 0 ? double.PositiveInfinity : 10 * Math.Log10(255.0 * 255.0 / mse);
        Assert.True(psnr >= 45.0, $"{kind} PSNR {psnr:F2} dB 低于 45 dB");
    }

    [Fact]
    public void Resize_IsDeterministic()
    {
        var source = BuildRgba(9, 7);
        var first = new byte[6 * 5 * 4];
        var second = new byte[6 * 5 * 4];
        Assert.True(ImageOps.Resize(new ImageView(source, 9, 7, 36), first, 6, 5, 24, ResizeOptions.Default, out var error), error.ToString());
        Assert.True(ImageOps.Resize(new ImageView(source, 9, 7, 36), second, 6, 5, 24, ResizeOptions.Default, out error), error.ToString());
        Assert.Equal(first, second);
    }

    [Fact]
    public void Transform_RotationsAndFlips_MapPixels()
    {
        // 2 列 3 行，每像素 R 通道记录唯一编号：offset/4。
        var source = new byte[2 * 3 * 4];
        for (var i = 0; i < 2 * 3; i++)
        {
            source[i * 4] = (byte)i;
            source[i * 4 + 3] = 255;
        }

        var rotated90 = new byte[3 * 2 * 4];
        Assert.True(ImageOps.Transform(new ImageView(source, 2, 3, 8), rotated90, 12, new TransformOptions { RotateDegrees = 90 }, out var dw, out var dh, out var error), error.ToString());
        Assert.Equal(3, dw);
        Assert.Equal(2, dh);
        Assert.Equal(4, rotated90[0]); // src(0,2)
        Assert.Equal(0, rotated90[2 * 4]); // src(0,0) 到右上

        var rotated180 = new byte[2 * 3 * 4];
        Assert.True(ImageOps.Transform(new ImageView(source, 2, 3, 8), rotated180, 8, new TransformOptions { RotateDegrees = 180 }, out _, out _, out error), error.ToString());
        Assert.Equal(5, rotated180[0]); // src(1,2)

        var rotated270 = new byte[3 * 2 * 4];
        Assert.True(ImageOps.Transform(new ImageView(source, 2, 3, 8), rotated270, 12, new TransformOptions { RotateDegrees = 270 }, out _, out _, out error), error.ToString());
        Assert.Equal(1, rotated270[0]); // src(1,0)

        var flipped = new byte[2 * 3 * 4];
        Assert.True(ImageOps.Transform(new ImageView(source, 2, 3, 8), flipped, 8, new TransformOptions { FlipHorizontal = true }, out _, out _, out error), error.ToString());
        Assert.Equal(1, flipped[0]); // src(1,0)
    }

    [Fact]
    public void Crop_CopiesRectangle()
    {
        var source = BuildRgba(4, 4);
        var destination = new byte[2 * 2 * 4];
        Assert.True(ImageOps.Crop(new ImageView(source, 4, 4, 16), 1, 1, 2, 2, destination, 8, out var error), error.ToString());
        Assert.Equal(source[(16 + 1 * 4)..((16 + 1 * 4) + 4)], destination[..4]);
    }

    [Fact]
    public void Crop_XNearIntMax_IsInvalidArgument()
    {
        // P0-C07：x + width 的 int 加法回绕为负时原校验放行，随后按负偏移 Slice 抛异常。
        var source = BuildRgba(4, 4);
        var destination = new byte[4 * 4 * 4];

        Assert.False(ImageOps.Crop(new ImageView(source, 4, 4, 16), int.MaxValue, 0, 1, 1, destination, 4, out var error));
        Assert.Equal(ProcessingError.InvalidArgument, error);

        Assert.False(ImageOps.Crop(new ImageView(source, 4, 4, 16), 0, int.MaxValue, 1, 1, destination, 4, out error));
        Assert.Equal(ProcessingError.InvalidArgument, error);
    }

    [Fact]
    public void Pad_CentersAndFills()
    {
        var source = BuildRgba(2, 2);
        var destination = new byte[4 * 4 * 4];
        var options = new PadOptions { Red = 9, Green = 8, Blue = 7, Alpha = 255 };
        Assert.True(ImageOps.Pad(new ImageView(source, 2, 2, 8), destination, 4, 4, 16, options, out var error), error.ToString());

        Assert.Equal(9, destination[0]);
        Assert.Equal(8, destination[1]);
        Assert.Equal(7, destination[2]);
        Assert.Equal(9, destination[4]); // 第二像素仍为背景（2x2 居中在 (1,1)）
        Assert.Equal(source[0], destination[(1 * 4 + 1) * 4]);
    }

    [Fact]
    public void Thumbnail_NoUpscale_AndPreservesAspect()
    {
        var source = BuildRgba(8, 4);
        var same = new byte[8 * 4 * 4];
        Assert.True(ImageOps.Thumbnail(new ImageView(source, 8, 4, 32), same, 100, 100, 32, ResizeOptions.Default, out var dw, out var dh, out var error), error.ToString());
        Assert.Equal(8, dw);
        Assert.Equal(4, dh);

        var half = new byte[4 * 2 * 4];
        Assert.True(ImageOps.Thumbnail(new ImageView(source, 8, 4, 32), half, 4, 4, 16, ResizeOptions.Default, out dw, out dh, out error), error.ToString());
        Assert.Equal(4, dw);
        Assert.Equal(2, dh);
    }

    [Fact]
    public void ResizeToMode_Dimensions()
    {
        var source = BuildRgba(8, 4);

        var stretch = new byte[5 * 3 * 4];
        Assert.True(ImageOps.ResizeToMode(new ImageView(source, 8, 4, 32), stretch, 5, 3, 20, ResizeMode.Stretch, ResizeOptions.Default, out var dw, out var dh, out var error), error.ToString());
        Assert.Equal(5, dw);
        Assert.Equal(3, dh);

        var fit = new byte[5 * 5 * 4];
        Assert.True(ImageOps.ResizeToMode(new ImageView(source, 8, 4, 32), fit, 5, 5, 20, ResizeMode.Fit, ResizeOptions.Default, out dw, out dh, out error), error.ToString());
        Assert.Equal(5, dw);
        Assert.Equal(5, dh);

        var fill = new byte[5 * 5 * 4];
        Assert.True(ImageOps.ResizeToMode(new ImageView(source, 8, 4, 32), fill, 5, 5, 20, ResizeMode.Fill, ResizeOptions.Default, out dw, out dh, out error), error.ToString());
        Assert.Equal(5, dw);
        Assert.Equal(5, dh);

        var crop = new byte[5 * 5 * 4];
        Assert.True(ImageOps.ResizeToMode(new ImageView(source, 8, 4, 32), crop, 5, 5, 20, ResizeMode.Crop, ResizeOptions.Default, out dw, out dh, out error), error.ToString());
        // ADR-027：Crop 改为「按目标比例居中裁剪再缩放到目标」，输出恒等于目标尺寸。
        Assert.Equal(5, dw);
        Assert.Equal(5, dh);
    }

    [Theory]
    [InlineData(ResizeMode.Stretch)]
    [InlineData(ResizeMode.Fit)]
    [InlineData(ResizeMode.Fill)]
    [InlineData(ResizeMode.Crop)]
    public void ResizeToMode_AllModesFillTargetCompletely(ResizeMode mode)
    {
        var source = BuildRgba(8, 4);
        var destination = new byte[5 * 5 * 4];
        // alpha 通道预置哨兵 0x7F：源 alpha 全 255、Fit 背景为 0，任何 mode 的合法输出都不应留下哨兵。
        for (var i = 0; i < 5 * 5; i++) destination[(i * 4) + 3] = 0x7F;

        Assert.True(ImageOps.ResizeToMode(new ImageView(source, 8, 4, 32), destination, 5, 5, 20, mode, ResizeOptions.Default, out var dw, out var dh, out var error), error.ToString());

        Assert.Equal(5, dw);
        Assert.Equal(5, dh);
        for (var i = 0; i < 5 * 5; i++)
        {
            Assert.NotEqual(0x7F, destination[(i * 4) + 3]);
        }
    }

    [Fact]
    public void ResizeToMode_Fit_TargetTooSmall_ReturnsDestinationTooSmall()
    {
        var source = BuildRgba(8, 4);
        var destination = new byte[5 * 5 * 4 - 4];

        Assert.False(ImageOps.ResizeToMode(new ImageView(source, 8, 4, 32), destination, 5, 5, 20, ResizeMode.Fit, ResizeOptions.Default, out _, out _, out var error));
        Assert.Equal(ProcessingError.DestinationTooSmall, error);
    }

    [Fact]
    public void Pad_DestinationSmallerThanSource_IsInvalidArgument()
    {
        // 审计修复锁定（2026-12-14）：目标小于源曾静默居中裁剪。
        var source = BuildRgba(8, 8);
        var destination = new byte[4 * 4 * 4];
        Assert.False(ImageOps.Pad(new ImageView(source, 8, 8, 32), destination, 4, 4, 16, PadOptions.Default, out var error));
        Assert.Equal(ProcessingError.InvalidArgument, error);
    }

    [Fact]
    public void Crop_RectOutOfRangeAndSmallDestination_ReportsInvalidArgument()
    {
        // 审计修复锁定（2026-12-14）：矩形非法先于容量校验，不再被 DestinationTooSmall 掩蔽。
        var source = BuildRgba(8, 8);
        var destination = new byte[4];
        Assert.False(ImageOps.Crop(new ImageView(source, 8, 8, 32), 100, 100, 4, 4, destination, 16, out var error));
        Assert.Equal(ProcessingError.InvalidArgument, error);
    }

    [Fact]
    public void ResizeToMode_Failure_ZeroesOutputDimensions()
    {
        // 审计修复锁定（2026-12-14）：失败时输出尺寸置 0，与 Rotate/Affine 同口径。
        var source = BuildRgba(8, 4);
        var destination = new byte[4];
        Assert.False(ImageOps.ResizeToMode(new ImageView(source, 8, 4, 32), destination, 5, 5, 4, ResizeMode.Fit, ResizeOptions.Default, out var width, out var height, out _));
        Assert.Equal(0, width);
        Assert.Equal(0, height);
    }

    [Fact]
    public void GetRotateSize_HugeSource_ReturnsDimensionTooLarge()
    {
        // 审计修复锁定（2026-12-14）：外接框超 int 曾被钳成 1×1 并报成功。
        // 源取 int.MaxValue 时 45 度外接框约 3.0e9，超越 int 上界。
        Assert.False(ImageOps.GetRotateSize(int.MaxValue, int.MaxValue, new RotateOptions { AngleDegrees = 45 }, out var width, out var height, out var error));
        Assert.Equal(ProcessingError.DimensionTooLarge, error);
        Assert.Equal(0, width);
        Assert.Equal(0, height);
    }

    [Fact]
    public void Resize_SteadyState_AllocationIsBounded()
    {
        var source = BuildRgba(64, 64);
        var destination = new byte[32 * 32 * 4];
        for (var i = 0; i < 5; i++)
        {
            Assert.True(ImageOps.Resize(new ImageView(source, 64, 64, 256), destination, 32, 32, 128, ResizeOptions.Default, out _));
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 20; i++)
        {
            Assert.True(ImageOps.Resize(new ImageView(source, 64, 64, 256), destination, 32, 32, 128, ResizeOptions.Default, out _));
        }

        var measured = (GC.GetAllocatedBytesForCurrentThread() - before) / 20;
        Assert.True(measured < 1024, $"缩放稳态分配 {measured} 字节/次，超过 1 KB");
    }

    private static byte[] BuildRgba(int width, int height)
    {
        var rgba = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            rgba[i * 4] = (byte)(i * 17);
            rgba[i * 4 + 1] = (byte)(i * 29);
            rgba[i * 4 + 2] = (byte)(i * 43);
            rgba[i * 4 + 3] = 255;
        }

        return rgba;
    }

    private static byte[] ReferenceResize(byte[] source, int sw, int sh, int dw, int dh, ResamplerKind kind)
    {
        var horizontal = new double[dw * sh * 4];
        var scaleX = (double)sw / dw;
        for (var y = 0; y < sh; y++)
        {
            for (var x = 0; x < dw; x++)
            {
                AccumulateRow(source, y * sw * 4, sw, dw, x, scaleX, kind, horizontal, (y * dw + x) * 4);
            }
        }

        var vertical = new double[dw * dh * 4];
        var scaleY = (double)sh / dh;
        for (var y = 0; y < dh; y++)
        {
            for (var x = 0; x < dw; x++)
            {
                AccumulateColumn(horizontal, dw, sh, dh, y, x, scaleY, kind, vertical, (y * dw + x) * 4);
            }
        }

        var result = new byte[dw * dh * 4];
        for (var i = 0; i < result.Length; i++)
        {
            var value = (int)Math.Round(vertical[i]);
            result[i] = value <= 0 ? (byte)0 : value >= 255 ? (byte)255 : (byte)value;
        }

        return result;
    }

    private static void AccumulateRow(byte[] source, int rowOffset, int sw, int dw, int x, double scale, ResamplerKind kind, double[] destination, int destinationOffset)
    {
        var (start, count, weights) = Weights(x, sw, dw, scale, kind);
        double r = 0, g = 0, b = 0, a = 0;
        for (var t = 0; t < count; t++)
        {
            var p = rowOffset + (start + t) * 4;
            r += weights[t] * source[p];
            g += weights[t] * source[p + 1];
            b += weights[t] * source[p + 2];
            a += weights[t] * source[p + 3];
        }

        destination[destinationOffset] = r;
        destination[destinationOffset + 1] = g;
        destination[destinationOffset + 2] = b;
        destination[destinationOffset + 3] = a;
    }

    private static void AccumulateColumn(double[] horizontal, int dw, int sh, int dh, int y, int x, double scale, ResamplerKind kind, double[] destination, int destinationOffset)
    {
        var (start, count, weights) = Weights(y, sh, dh, scale, kind);
        double r = 0, g = 0, b = 0, a = 0;
        for (var t = 0; t < count; t++)
        {
            var p = ((start + t) * dw + x) * 4;
            r += weights[t] * horizontal[p];
            g += weights[t] * horizontal[p + 1];
            b += weights[t] * horizontal[p + 2];
            a += weights[t] * horizontal[p + 3];
        }

        destination[destinationOffset] = r;
        destination[destinationOffset + 1] = g;
        destination[destinationOffset + 2] = b;
        destination[destinationOffset + 3] = a;
    }

    private static (int Start, int Count, double[] Weights) Weights(int index, int sourceSize, int destinationSize, double scale, ResamplerKind kind)
    {
        var filterScale = Math.Max(1.0, scale);
        var radius = kind switch
        {
            ResamplerKind.Bilinear => 1.0,
            ResamplerKind.Bicubic => 2.0,
            ResamplerKind.Lanczos2 => 2.0,
            _ => 3.0,
        };
        var support = radius * filterScale;
        var center = (index + 0.5) * scale;
        var start = Math.Max(0, (int)Math.Ceiling(center - support - 0.5));
        var end = Math.Min(sourceSize - 1, (int)Math.Floor(center + support - 0.5));
        if (end < start)
        {
            start = Math.Clamp((int)center, 0, sourceSize - 1);
            end = start;
        }

        var count = end - start + 1;
        var weights = new double[count];
        double sum = 0;
        for (var t = 0; t < count; t++)
        {
            var distance = (start + t + 0.5 - center) / filterScale;
            weights[t] = Kernel(kind, distance);
            sum += weights[t];
        }

        if (sum <= 0)
        {
            weights[0] = 1;
            sum = 1;
        }

        for (var t = 0; t < count; t++)
        {
            weights[t] /= sum;
        }

        return (start, count, weights);
    }

    private static double Kernel(ResamplerKind kind, double x)
    {
        var absolute = Math.Abs(x);
        switch (kind)
        {
            case ResamplerKind.Bilinear:
                return absolute < 1 ? 1 - absolute : 0;
            case ResamplerKind.Bicubic:
                if (absolute < 1) return (1.5 * absolute - 2.5) * absolute * absolute + 1;
                if (absolute < 2) return ((-0.5 * absolute + 2.5) * absolute - 4) * absolute + 2;
                return 0;
            case ResamplerKind.Lanczos2:
                return Lanczos(absolute, 2);
            default:
                return Lanczos(absolute, 3);
        }
    }

    private static double Lanczos(double absolute, int lobes)
    {
        if (absolute >= lobes) return 0;
        if (absolute == 0) return 1;
        var pix = Math.PI * absolute;
        return lobes * Math.Sin(pix) * Math.Sin(pix / lobes) / (pix * pix);
    }
}
