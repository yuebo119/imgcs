// QOI 与 Netpbm 编解码测试：对拍独立实现（ImageSharp）与往返。
using ImgCs.TestKit;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Qoi;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Qoi")]
[Trait("Category", "qoi")]
public class QoiTests
{
    [Theory]
    [InlineData(1, 1)]
    [InlineData(17, 13)]
    [InlineData(64, 64)]
    public void DecodesImageSharpEncodedQoi(int width, int height)
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 5);
        using var image = Image.LoadPixelData<Rgba32>(rgba, width, height);
        using var stream = new MemoryStream();
        image.Save(stream, new QoiEncoder());
        var qoi = stream.ToArray();

        var destination = new byte[width * height * 4];
        Assert.True(ImageCodec.TryDecodeInto(qoi, destination, width * 4, out var info, out var error, DecodeOptions.Default), error.ToString());
        Assert.Equal(width, info.Width);
        Assert.Equal(height, info.Height);
        Assert.Equal(rgba, destination);
    }

    [Fact]
    public void RoundTrip_OursToOurs_IsByteExact()
    {
        const int width = 40;
        const int height = 30;
        var rgba = TestCorpus.Build(TestCorpusProfile.WhiteNoise, width, height, 8);
        var encoded = new byte[ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Qoi)];
        Assert.True(ImageCodec.TryEncodeQoi(rgba, width, height, width * 4, encoded, out var written, out var error), error.ToString());

        var decoded = new byte[width * height * 4];
        Assert.True(ImageCodec.TryDecodeInto(encoded.AsSpan(0, written), decoded, width * 4, out _, out var decodeError, DecodeOptions.Default), decodeError.ToString());
        Assert.Equal(rgba, decoded);
    }

    [Fact]
    public void EncodedQoi_IsReadableByReferenceDecoder()
    {
        const int width = 24;
        const int height = 18;
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, width, height, 2);
        var encoded = new byte[ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Qoi)];
        Assert.True(ImageCodec.TryEncodeQoi(rgba, width, height, width * 4, encoded, out var written, out var error), error.ToString());

        using var image = Image.Load<Rgba32>(encoded.AsSpan(0, written).ToArray());
        var pixels = new byte[width * height * 4];
        image.CopyPixelDataTo(pixels);
        Assert.Equal(rgba, pixels);
    }

    [Fact]
    public void TruncatedQoi_Fails()
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, 32, 32, 3);
        var encoded = new byte[ImageCodec.GetMaxEncodedSize(32, 32, ImageFormat.Qoi)];
        ImageCodec.TryEncodeQoi(rgba, 32, 32, 32 * 4, encoded, out var written, out _);

        var destination = new byte[32 * 32 * 4];
        Assert.False(ImageCodec.TryDecodeInto(encoded.AsSpan(0, written / 2), destination, 32 * 4, out _, out var error, DecodeOptions.Default));
        Assert.NotEqual(DecodeError.None, error);
    }
}

[Trait("Category", "Pbm")]
[Trait("Category", "pbm")]
public class PbmTests
{
    [Theory]
    [InlineData("P1", true)]
    [InlineData("P2", true)]
    [InlineData("P3", true)]
    [InlineData("P4", false)]
    [InlineData("P5", false)]
    [InlineData("P6", false)]
    public void DecodesAllSixVariants(string magic, bool ascii)
    {
        var pbm = BuildSample(magic, 5, 4);
        Assert.Equal(ascii, magic is "P1" or "P2" or "P3");
        var destination = new byte[5 * 4 * 4];
        Assert.True(ImageCodec.TryDecodeInto(pbm, destination, 5 * 4, out var info, out var error, DecodeOptions.Default), error.ToString());
        Assert.Equal(5, info.Width);
        Assert.Equal(4, info.Height);
        Assert.Equal(ImageFormat.Pbm, info.Format);
    }

    [Fact]
    public void BinaryVariants_MatchReferenceDecoder()
    {
        foreach (var magic in new[] { "P4", "P5", "P6" })
        {
            var pbm = BuildSample(magic, 9, 7);
            var expected = DecodeWithImageSharp(pbm);
            var destination = new byte[9 * 7 * 4];
            Assert.True(ImageCodec.TryDecodeInto(pbm, destination, 9 * 4, out _, out var error, DecodeOptions.Default), $"{magic}: {error}");
            Assert.Equal(expected, destination);
        }
    }

    [Fact]
    public void ColorP6_DoesNotReportGrayscale()
    {
        // 审计修复锁定（2026-12-14）：P1 到 P6 曾一律报 isGrayscale=true。
        const int width = 8, height = 8;
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 42);
        var encoded = new byte[ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Pbm)];
        Assert.True(ImageCodec.TryEncodePbm(rgba, width, height, width * 4, PbmEncodeOptions.Default, encoded, out var written, out var error), error.ToString());

        Assert.True(ImageCodec.TryReadInfo(encoded.AsSpan(0, written), out var info, out var readError), readError.ToString());
        Assert.False(info.IsGrayscale);
    }

    [Fact]
    public void RoundTrip_BinaryGrayAndRgb()
    {
        foreach (var (width, height, profile) in new[] { (16, 16, TestCorpusProfile.Gradient), (9, 5, TestCorpusProfile.UiLowEntropy) })
        {
            var rgba = MakeGrayOrRgb(profile, width, height);
            var encoded = new byte[ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Pbm)];
            Assert.True(ImageCodec.TryEncodePbm(rgba, width, height, width * 4, PbmEncodeOptions.Default, encoded, out var written, out var error), error.ToString());

            var decoded = new byte[width * height * 4];
            Assert.True(ImageCodec.TryDecodeInto(encoded.AsSpan(0, written), decoded, width * 4, out _, out var decodeError, DecodeOptions.Default), decodeError.ToString());
            Assert.Equal(rgba, decoded);
        }
    }

    [Fact]
    public void SixteenBitGray_NormalizesPerRequirement()
    {
        // P5，maxval 65535，样本 0/1/128/32767/65535 → 0/0/0/127/255（(v*255+32767)/65535）
        var samples = new[] { 0, 1, 128, 32767, 65535 };
        var header = "P5\n5 1\n65535\n"u8.ToArray();
        var data = new byte[header.Length + samples.Length * 2];
        header.CopyTo(data, 0);
        for (var i = 0; i < samples.Length; i++)
        {
            data[header.Length + i * 2] = (byte)(samples[i] >> 8);
            data[header.Length + i * 2 + 1] = (byte)samples[i];
        }

        var destination = new byte[5 * 4];
        Assert.True(ImageCodec.TryDecodeInto(data, destination, 20, out _, out var error, DecodeOptions.Default), error.ToString());
        Assert.Equal(new byte[] { 0, 0, 0, 127, 255 }, new[] { destination[0], destination[4], destination[8], destination[12], destination[16] });
    }

    [Fact]
    public void InvalidMagicOrEmpty_Fails()
    {
        Assert.False(ImageCodec.TryDecodeInto("P9 1 1\n"u8, new byte[4], 4, out _, out var error, DecodeOptions.Default));
        Assert.NotEqual(DecodeError.None, error);
        Assert.False(ImageCodec.TryDecodeInto([], new byte[4], 4, out _, out _, DecodeOptions.Default));
    }

    private static byte[] BuildSample(string magic, int width, int height)
    {
        var position = 0;
        var stream = new MemoryStream();
        void Write(string text)
        {
            var bytes = System.Text.Encoding.ASCII.GetBytes(text);
            stream.Write(bytes);
            position += bytes.Length;
        }

        Write($"{magic}\n{width} {height}\n");
        if (magic is not ("P1" or "P4")) Write("255\n");

        var random = new Random(42);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                switch (magic)
                {
                    case "P1":
                        Write(random.Next(2) + " ");
                        break;
                    case "P2":
                        Write(random.Next(256) + " ");
                        break;
                    case "P3":
                        Write($"{random.Next(256)} {random.Next(256)} {random.Next(256)} ");
                        break;
                    case "P4":
                        break;
                    case "P5":
                        stream.WriteByte((byte)random.Next(256));
                        break;
                    case "P6":
                        stream.WriteByte((byte)random.Next(256));
                        stream.WriteByte((byte)random.Next(256));
                        stream.WriteByte((byte)random.Next(256));
                        break;
                }
            }

            if (magic is "P1" or "P2" or "P3") Write("\n");
        }

        if (magic == "P4")
        {
            for (var y = 0; y < height; y++)
            {
                var row = new byte[(width + 7) / 8];
                for (var x = 0; x < width; x++) if (random.Next(2) == 1) row[x >> 3] |= (byte)(0x80 >> (x & 7));
                stream.Write(row);
            }
        }

        return stream.ToArray();
    }

    private static byte[] DecodeWithImageSharp(byte[] pbm)
    {
        using var image = Image.Load<Rgba32>(pbm);
        var pixels = new byte[image.Width * image.Height * 4];
        image.CopyPixelDataTo(pixels);
        return pixels;
    }

    private static byte[] MakeGrayOrRgb(TestCorpusProfile profile, int width, int height)
    {
        var rgba = TestCorpus.Build(profile, width, height, 4);
        for (var i = 0; i < width * height; i++)
        {
            rgba[i * 4] = (byte)(i % 256);
            rgba[i * 4 + 1] = (byte)(i % 256);
            rgba[i * 4 + 2] = (byte)(i % 256);
            rgba[i * 4 + 3] = 255;
        }

        return rgba;
    }
}
