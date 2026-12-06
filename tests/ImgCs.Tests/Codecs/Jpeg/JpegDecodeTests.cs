using ImgCs.Codecs.Jpeg;
using ImgCs.Codecs.Jpeg.Kernels;
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Jpeg")]
[Trait("Category", "jpeg")]
public class JpegDecodeTests
{
    [Fact]
    public void Baseline420_DecodesAndMatchesReferenceDecoder()
    {
        var jpeg = JpegFixtures.Encode(32, 32, quality: 92);
        var (info, actual) = Decode(jpeg);

        Assert.Equal(ImageFormat.Jpeg, info.Format);
        Assert.Equal(32, info.Width);
        Assert.Equal(32, info.Height);

        var expected = DecodeWithSdcb(jpeg);
        var summary = Oracle.Compare(expected, actual);
        Assert.True(Oracle.MeetsLossyCriteria(summary), $"PSNR {summary.Psnr:F2} dB、最大误差 {summary.MaxAbsoluteError} 未过 38dB/3LSB 判据");
    }

    [Fact]
    public void Baseline444_DecodesSuccessfully()
    {
        var jpeg = JpegFixtures.Encode(32, 32, subsampling: Sdcb.SimdCodecs.Jpeg.JpegSubsampling.Chroma444, quality: 95);
        var (info, actual) = Decode(jpeg);

        Assert.Equal(32, info.Width);
        var expected = DecodeWithSdcb(jpeg);
        var summary = Oracle.Compare(expected, actual);
        Assert.True(Oracle.MeetsLossyCriteria(summary), $"PSNR {summary.Psnr:F2} dB、最大误差 {summary.MaxAbsoluteError} 未过判据");
    }

    [Fact]
    public void Progressive_Decodes()
    {
        var jpeg = JpegFixtures.Encode(32, 32, progressive: true, quality: 90);
        var (info, actual) = Decode(jpeg);

        Assert.True(info.IsInterlaced);

        var expected = DecodeWithSdcb(jpeg);
        var summary = Oracle.Compare(expected, actual);
        Assert.True(summary.Psnr >= 38, $"渐进式 PSNR {summary.Psnr:F2} dB 低于 38 dB 下限");
    }

    [Theory]
    [InlineData(32, 32, 90)]
    [InlineData(64, 64, 75)]
    [InlineData(37, 21, 95)]
    [InlineData(48, 48, 60)]
    public void Progressive_MatchesLossyCriteria(int width, int height, int quality)
    {
        var jpeg = JpegFixtures.Encode(width, height, progressive: true, quality: quality);
        var (_, actual) = Decode(jpeg);
        var expected = DecodeWithSdcb(jpeg);
        var summary = Oracle.Compare(expected, actual);
        Assert.True(Oracle.MeetsLossyCriteria(summary), $"渐进式 {width}x{height} q{quality} PSNR {summary.Psnr:F2} dB、最大误差 {summary.MaxAbsoluteError}");
    }

    [Fact]
    public void RestartInterval_DecodesSuccessfully()
    {
        var jpeg = JpegFixtures.Encode(64, 64, restartInterval: 2, quality: 90);
        var (_, actual) = Decode(jpeg);

        // 跨解码器对照比「与精确参考」宽：两实现的上采样与 IDCT 舍入不同，逐像素峰值可达 4 LSB。
        var expected = DecodeWithSdcb(jpeg);
        var summary = Oracle.Compare(expected, actual);
        Assert.True(summary.Psnr >= 40, $"重启间隔 PSNR {summary.Psnr:F2} dB 过低");
        Assert.True(summary.MaxAbsoluteError <= 8, $"重启间隔最大误差 {summary.MaxAbsoluteError} 过大");
    }

    [Fact]
    public void TruncatedInput_ReturnsFalse()
    {
        var jpeg = JpegFixtures.Encode(32, 32);
        var cut = jpeg.AsSpan(0, jpeg.Length / 2);
        var destination = new byte[32 * 32 * 4];

        Assert.False(ImageCodec.TryDecodeInto(cut, destination, 32 * 4, out _, out var error, DecodeOptions.Default));
        Assert.NotEqual(DecodeError.None, error);
    }

    [Fact]
    public void DestinationTooSmall_ReturnsFalse()
    {
        var jpeg = JpegFixtures.Encode(32, 32);
        var destination = new byte[16 * 32 * 4];

        Assert.False(ImageCodec.TryDecodeInto(jpeg, destination, 32 * 4, out _, out var error, DecodeOptions.Default));
        Assert.Equal(DecodeError.DestinationTooSmall, error);
    }

    [Fact]
    public void TryReadInfo_ReportsDimensionsWithoutFullDecode()
    {
        var jpeg = JpegFixtures.Encode(48, 24);
        Assert.True(ImageCodec.TryReadInfo(jpeg, out var info, out var error, DecodeOptions.Default), error.ToString());
        Assert.Equal(48, info.Width);
        Assert.Equal(24, info.Height);
        Assert.Equal(ImageFormat.Jpeg, info.Format);
    }

    [Fact]
    public void UpsampleThreeTiers_ProduceIdenticalBytes()
    {
        var random = new Random(11);
        var source = new byte[37];
        random.NextBytes(source);
        var scalar = new byte[source.Length * 2];
        var v128 = new byte[source.Length * 2];
        var v256 = new byte[source.Length * 2];

        Upsample.Horizontal2Scalar(source, scalar);
        Upsample.Horizontal2Vector128(source, v128);

        Assert.Equal(scalar, v128);

        // Vector256 档是 X86 专属实现（Sse2 交错），非 X86 平台（ARM64）没有对应形态。
        if (System.Runtime.Intrinsics.X86.Sse2.IsSupported)
        {
            Upsample.Horizontal2Vector256(source, v256);
            Assert.Equal(scalar, v256);
        }
    }

    [Fact]
    public void ColorConvertThreeTiers_ProduceIdenticalBytes()
    {
        var random = new Random(12);
        var y = new byte[64];
        var cb = new byte[64];
        var cr = new byte[64];
        random.NextBytes(y);
        random.NextBytes(cb);
        random.NextBytes(cr);

        var scalar = new byte[64 * 4];
        var v128 = new byte[64 * 4];
        var v256 = new byte[64 * 4];

        ColorConvert.YCbCrToRgbaScalar(y, cb, cr, scalar, 64);
        ColorConvert.YCbCrToRgbaVector128(y, cb, cr, v128, 64);
        ColorConvert.YCbCrToRgbaVector256(y, cb, cr, v256, 64);

        Assert.Equal(scalar, v128);
        Assert.Equal(scalar, v256);
    }

    [Fact]
    public void VerticalUpsampleThreeTiers_ProduceIdenticalBytes()
    {
        var random = new Random(13);
        var above = new byte[33];
        var current = new byte[33];
        var below = new byte[33];
        random.NextBytes(above);
        random.NextBytes(current);
        random.NextBytes(below);

        var scalar = new byte[33];
        var v128 = new byte[33];
        var v256 = new byte[33];

        Upsample.VerticalRowScalar(above, current, below, evenRow: true, scalar);
        Upsample.VerticalRowVector128(above, current, below, evenRow: true, v128);

        Assert.Equal(scalar, v128);

        // Vector256 档是 X86 专属实现（Avx2 宽装载），非 X86 平台（ARM64）没有对应形态。
        if (System.Runtime.Intrinsics.X86.Avx2.IsSupported)
        {
            Upsample.VerticalRowVector256(above, current, below, evenRow: true, v256);
            Assert.Equal(scalar, v256);
        }
    }

    private static (ImageInfo Info, byte[] Pixels) Decode(byte[] jpeg, int? width = null, int? height = null)
    {
        Assert.True(ImageCodec.TryReadInfo(jpeg, out var info, out var infoError, DecodeOptions.Default), infoError.ToString());
        var w = width ?? info.Width;
        var h = height ?? info.Height;
        var destination = new byte[w * h * 4];
        Assert.True(ImageCodec.TryDecodeInto(jpeg, destination, w * 4, out var decoded, out var error, DecodeOptions.Default), error.ToString());
        return (decoded, destination);
    }

    private static byte[] DecodeWithSdcb(byte[] jpeg)
    {
        // 对照解码：公开 API 黑盒调用（compliance CR-05）。ImageSharp 的色度上采样相位与两者不同
        // （两者互差约 27 dB），不能作精度基准；Sdcb 与本库同相（实测约 50 dB、最大 3 LSB）。
        using var image = Sdcb.SimdCodecs.ImageCodecs.Decode(jpeg, Sdcb.SimdCodecs.Abstractions.PixelFormat.Rgba32);
        return image.Pixels.ToArray();
    }
}
