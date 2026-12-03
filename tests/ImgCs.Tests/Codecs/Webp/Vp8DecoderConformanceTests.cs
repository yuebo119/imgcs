// 最小 VP8 流的一致性用例：测试侧编码器造已知系数，比较本库解码与独立解码结果。
using ImgCs.Codecs.Webp.Vp8;
using ImgCs.TestKit;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Webp")]
[Trait("Category", "webp")]
public class Vp8DecoderConformanceTests
{
    [Fact]
    public void BoolCoder_RoundTrip()
    {
        var random = new Random(7);
        var bits = new int[512];
        var probs = new int[512];
        for (var i = 0; i < bits.Length; i++)
        {
            probs[i] = random.Next(1, 256);
            bits[i] = random.Next(2);
        }

        var encoder = new Vp8BoolEncoder();
        for (var i = 0; i < bits.Length; i++) encoder.Write(probs[i], bits[i]);
        var bytes = encoder.Flush();

        var decoder = new Vp8BoolDecoder(bytes, 0, bytes.Length);
        for (var i = 0; i < bits.Length; i++)
        {
            Assert.Equal(bits[i], decoder.ReadBit(probs[i]));
        }
    }

    [Fact]
    public void FlatLuma_FromY2Dc()
    {
        var y2 = new int[16];
        y2[0] = 4;
        var webp = Wrap(Vp8TestEncoder.Encode(y2, EmptyBlocks(), EmptyBlocks(), EmptyBlocks()));

        var (ours, reference) = DecodeBoth(webp);
        var summary = Oracle.Compare(reference, ours);
        Assert.True(summary.Psnr >= 45 && summary.MaxAbsoluteError <= 2, $"与独立解码差异过大：PSNR {summary.Psnr:F2}、最大误差 {summary.MaxAbsoluteError}");
        // 系数 4 × 反量化 40 → WHT 20 → IDCT 5，预测 128 → 133（YUV→RGB 后 134 上下）
        Assert.InRange(ours[0], 132, 135);
        Assert.Equal(ours[0], ours[(5 * 16 + 9) * 4]);
    }

    [Fact]
    public void LumaWithAc_AndChromaDc()
    {
        var y2 = new int[16];
        y2[0] = 2;
        var blocks = EmptyBlocks();
        blocks[0][1] = 3;
        blocks[5][2] = -2;
        var u = EmptyBlocks();
        var v = EmptyBlocks();
        for (var i = 0; i < 4; i++)
        {
            u[i][0] = -3;
            v[i][0] = 5;
        }

        var webp = Wrap(Vp8TestEncoder.Encode(y2, blocks, u, v));
        var (ours, reference) = DecodeBoth(webp);
        var summary = Oracle.Compare(reference, ours);
        Assert.True(summary.Psnr >= 45 && summary.MaxAbsoluteError <= 2, $"与独立解码差异过大：PSNR {summary.Psnr:F2}、最大误差 {summary.MaxAbsoluteError}");

        // 色度 DC 必须真实生效：与非零色度清零的同一流比较应有差异
        var neutral = Wrap(Vp8TestEncoder.Encode(y2, blocks, EmptyBlocks(), EmptyBlocks()));
        var (neutralPixels, _) = DecodeBoth(neutral);
        Assert.False(ours.AsSpan().SequenceEqual(neutralPixels), "色度 DC 未生效");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    public void BPredictionModes_MatchReference(int mode)
    {
        var webp = Wrap(Vp8TestEncoder.Encode(new int[16], EmptyBlocks(), EmptyBlocks(), EmptyBlocks(), mode));
        var (ours, reference) = DecodeBoth(webp);
        var summary = Oracle.Compare(reference, ours);
        Assert.True(summary.Psnr >= 45 && summary.MaxAbsoluteError <= 2, $"子块模式 {mode} 差异过大：PSNR {summary.Psnr:F2}、最大误差 {summary.MaxAbsoluteError}");
    }

    [Fact]
    public void HugeCoefficients_AreClampedWithoutOverflow()
    {
        // P0-C09：cat6 系数（最大约 4095）在最大 quantizer 下反量化后超出 int16，
        // 原实现在 int32 做 35468/20091 乘法溢出（静默错像素）。钳位后解码成功且结果确定。
        var y2 = new int[16];
        y2[0] = 1024;
        var blocks = EmptyBlocks();
        for (var b = 0; b < 16; b++)
        {
            blocks[b][0] = 2047;
            for (var i = 1; i < 16; i++) blocks[b][i] = -2047;
        }

        var webp = Wrap(Vp8TestEncoder.Encode(y2, blocks, EmptyBlocks(), EmptyBlocks(), quantizer: 127));
        var first = new byte[16 * 16 * 4];
        Assert.True(ImageCodec.TryDecodeInto(webp, first, 16 * 4, out _, out var error, DecodeOptions.Default), error.ToString());

        var second = new byte[16 * 16 * 4];
        Assert.True(ImageCodec.TryDecodeInto(webp, second, 16 * 4, out _, out _));
        Assert.Equal(first, second);
    }

    private static int[][] EmptyBlocks()
    {
        var blocks = new int[16][];
        for (var i = 0; i < 16; i++) blocks[i] = new int[16];
        return blocks;
    }

    private static byte[] Wrap(byte[] vp8)
    {
        var riffSize = 4 + 8 + vp8.Length + (vp8.Length & 1);
        var buffer = new byte[8 + riffSize];
        buffer[0] = (byte)'R';
        buffer[1] = (byte)'I';
        buffer[2] = (byte)'F';
        buffer[3] = (byte)'F';
        BitConverter.TryWriteBytes(buffer.AsSpan(4), riffSize);
        buffer[8] = (byte)'W';
        buffer[9] = (byte)'E';
        buffer[10] = (byte)'B';
        buffer[11] = (byte)'P';
        buffer[12] = (byte)'V';
        buffer[13] = (byte)'P';
        buffer[14] = (byte)'8';
        buffer[15] = (byte)' ';
        BitConverter.TryWriteBytes(buffer.AsSpan(16), vp8.Length);
        vp8.CopyTo(buffer, 20);
        return buffer;
    }

    private static (byte[] Ours, byte[] Reference) DecodeBoth(byte[] webp)
    {
        var ours = new byte[16 * 16 * 4];
        Assert.True(ImageCodec.TryDecodeInto(webp, ours, 16 * 4, out _, out var error, DecodeOptions.Default), error.ToString());

        using var image = Image.Load<Rgba32>(new MemoryStream(webp));
        var reference = new byte[16 * 16 * 4];
        image.CopyPixelDataTo(reference);
        return (ours, reference);
    }
}
