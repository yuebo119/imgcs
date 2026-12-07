using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

/// <summary>
/// JPEG 4:2:0 色度质量下限（ADR-034）：本库与同参数主流编码器同档；
/// 8 px 棋盘/分界的绝对上限由 2×2 色度网格决定，测试锁定可达成部分，防止回退。
/// </summary>
[Trait("Category", "Jpeg")]
[Trait("Category", "jpeg")]
public class JpegChromaQualityTests
{
    [Fact]
    public void Checkerboard_420IsAtChromaGridCeiling_444IsNearLossless()
    {
        var rgba = Checkerboard(256, 8);
        var (psnr420, _) = EncodeAndMeasure(rgba, 256, JpegSampling.Ycbcr420);
        var (psnr444, _) = EncodeAndMeasure(rgba, 256, JpegSampling.Ycbcr444);

        Assert.True(psnr420 >= 15.0, $"4:2:0 棋盘 PSNR {psnr420:F2} dB 低于行业同档下限 15 dB");
        Assert.True(psnr444 >= 45.0, $"4:4:4 棋盘 PSNR {psnr444:F2} dB 低于 45 dB");
        Assert.True(psnr444 - psnr420 >= 30.0, $"4:4:4 与 4:2:0 差值 {psnr444 - psnr420:F2} dB 低于 30 dB");
    }

    [Fact]
    public void ColorSplit_420PreservesFlatRegions()
    {
        var rgba = ColorSplit(256);
        var (psnr420, _) = EncodeAndMeasure(rgba, 256, JpegSampling.Ycbcr420);
        var (psnr444, _) = EncodeAndMeasure(rgba, 256, JpegSampling.Ycbcr444);

        Assert.True(psnr420 >= 33.0, $"4:2:0 分界 PSNR {psnr420:F2} dB 低于行业同档下限 33 dB");
        Assert.True(psnr444 >= 45.0, $"4:4:4 分界 PSNR {psnr444:F2} dB 低于 45 dB");
    }

    [Fact]
    public void Photo_420IsWithin2DbOf444AndAtLeast15PercentSmaller()
    {
        var rgba = Photo(512, 7);
        var (psnr420, size420) = EncodeAndMeasure(rgba, 512, JpegSampling.Ycbcr420);
        var (psnr444, size444) = EncodeAndMeasure(rgba, 512, JpegSampling.Ycbcr444);

        Assert.True(psnr444 - psnr420 <= 2.0, $"照片 4:4:4 与 4:2:0 差 {psnr444 - psnr420:F2} dB 超过 2 dB");
        var ratio = (double)size420 / size444;
        Assert.True(ratio <= 0.85, $"4:2:0 体积比 {ratio:F3} 未达到 ≤0.85");
    }

    private static (double Psnr, int Bytes) EncodeAndMeasure(byte[] rgba, int size, JpegSampling sampling)
    {
        var bound = ImageCodec.GetMaxEncodedSize(size, size, ImageFormat.Jpeg);
        var jpeg = new byte[bound];
        Assert.True(
            ImageCodec.TryEncodeJpeg(rgba, size, size, size * 4, new JpegEncodeOptions { Quality = 85, Sampling = sampling }, jpeg, out var written, out var error),
            error.ToString());

        var decoded = new byte[size * size * 4];
        Assert.True(ImageCodec.TryDecodeInto(jpeg.AsSpan(0, written), decoded, size * 4, out _, out var decodeError, DecodeOptions.Default), decodeError.ToString());

        double sum = 0;
        for (var i = 0; i < rgba.Length; i++)
        {
            if ((i & 3) == 3) continue;
            var diff = rgba[i] - decoded[i];
            sum += diff * diff;
        }

        var mse = sum / (size * size * 3.0);
        var psnr = mse <= 0 ? double.PositiveInfinity : 10 * Math.Log10(255.0 * 255.0 / mse);
        return (psnr, written);
    }

    private static byte[] Checkerboard(int size, int block)
    {
        var rgba = new byte[size * size * 4];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var i = (y * size + x) * 4;
                var red = ((x / block + y / block) & 1) == 0;
                rgba[i] = (byte)(red ? 255 : 0);
                rgba[i + 1] = 0;
                rgba[i + 2] = (byte)(red ? 0 : 255);
                rgba[i + 3] = 255;
            }
        }

        return rgba;
    }

    private static byte[] ColorSplit(int size)
    {
        var rgba = new byte[size * size * 4];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var i = (y * size + x) * 4;
                var red = x < size / 2;
                rgba[i] = (byte)(red ? 255 : 0);
                rgba[i + 1] = 0;
                rgba[i + 2] = (byte)(red ? 0 : 255);
                rgba[i + 3] = 255;
            }
        }

        return rgba;
    }

    private static byte[] Photo(int size, int seed)
    {
        var rgba = new byte[size * size * 4];
        var rng = new Random(seed);
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var i = (y * size + x) * 4;
                var baseValue = (int)(128 + (80 * Math.Sin(x * 0.02) * Math.Cos(y * 0.017)));
                rgba[i] = (byte)Math.Clamp(baseValue + rng.Next(-18, 19), 0, 255);
                rgba[i + 1] = (byte)Math.Clamp(baseValue + 20 + rng.Next(-18, 19), 0, 255);
                rgba[i + 2] = (byte)Math.Clamp(baseValue + 40 + rng.Next(-18, 19), 0, 255);
                rgba[i + 3] = 255;
            }
        }

        return rgba;
    }
}
