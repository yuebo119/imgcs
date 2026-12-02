// BMP 能力矩阵补充用例：1/4/8/16 位、位域与 RLE4（矩阵内每格一个通过用例）。
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Bmp")]
[Trait("Category", "bmp")]
public class BmpCapabilityTests
{
    [Fact]
    public void OneBit_WithTwoColorPalette()
    {
        // 8×2，底行 0xAA（索引 1,0,1,0…），顶行 0x55
        var pixels = new byte[] { 0xAA, 0x00, 0x00, 0x00, 0x55, 0x00, 0x00, 0x00 };
        var palette = new byte[] { 0, 0, 0, 0, 255, 255, 255, 0 };
        var bmp = Build(8, 2, 1, 0, palette, pixels);

        var rgba = Decode(bmp);
        AssertPixel(rgba, 8, 0, 0, 0, 0, 0);
        AssertPixel(rgba, 8, 1, 0, 255, 255, 255);
        AssertPixel(rgba, 8, 0, 1, 255, 255, 255);
        AssertPixel(rgba, 8, 1, 1, 0, 0, 0);
    }

    [Fact]
    public void FourBit_WithPalette()
    {
        var palette = new byte[16 * 4];
        for (var i = 0; i < 16; i++)
        {
            palette[i * 4] = (byte)(i * 15);
            palette[i * 4 + 1] = (byte)(255 - i * 15);
            palette[i * 4 + 2] = (byte)(i * 10);
        }

        // 4 像素一行：索引 0,1,2,3 → 两个字节，行补齐到 4 字节
        var bmp = Build(4, 1, 4, 0, palette, [0x01, 0x23, 0x00, 0x00]);
        var rgba = Decode(bmp);
        AssertPixel(rgba, 4, 1, 0, 10, 240, 15);
        AssertPixel(rgba, 4, 2, 0, 20, 225, 30);
    }

    [Fact]
    public void EightBit_WithPalette()
    {
        var palette = new byte[256 * 4];
        for (var i = 0; i < 256; i++)
        {
            palette[i * 4] = (byte)i;
            palette[i * 4 + 1] = (byte)(255 - i);
            palette[i * 4 + 2] = (byte)(i / 2);
        }

        var bmp = Build(4, 1, 8, 0, palette, [0, 1, 2, 3]);
        var rgba = Decode(bmp);
        AssertPixel(rgba, 4, 0, 0, 0, 255, 0);
        AssertPixel(rgba, 4, 3, 0, 1, 252, 3);
    }

    [Fact]
    public void SixteenBit_Rgb555()
    {
        // 0x7C00 = 红，0x03E0 = 绿，0x001F = 蓝
        var bmp = Build(3, 1, 16, 0, [], [0x00, 0x7C, 0xE0, 0x03, 0x1F, 0x00, 0x00, 0x00]);
        var rgba = Decode(bmp);
        AssertPixel(rgba, 3, 0, 0, 255, 0, 0);
        AssertPixel(rgba, 3, 1, 0, 0, 255, 0);
        AssertPixel(rgba, 3, 2, 0, 0, 0, 255);
    }

    [Fact]
    public void ThirtyTwoBit_Bitfields_WithAlpha()
    {
        // BI_BITFIELDS + 自定义掩码：A=0xFF000000、R=0x00FF0000、G=0x0000FF00、B=0x000000FF
        uint[] masks = [0x00FF0000, 0x0000FF00, 0x000000FF, 0xFF000000];
        var pixels = new byte[]
        {
            0x00, 0x00, 0xFF, 0x80, // B=0,G=0,R=255,A=128
            0x00, 0xFF, 0x00, 0xFF, // G=255
        };
        var bmp = Build(2, 1, 32, 3, [], pixels, masks);

        var rgba = Decode(bmp);
        Assert.True(rgba[0] == 255 && rgba[1] == 0 && rgba[2] == 0, $"像素 0 RGB 实际 ({rgba[0]},{rgba[1]},{rgba[2]})");
        Assert.True(rgba[3] == 128, $"alpha 期望 128 实际 {rgba[3]}");
        Assert.True(rgba[4] == 0 && rgba[5] == 255 && rgba[6] == 0, $"像素 1 RGB 实际 ({rgba[4]},{rgba[5]},{rgba[6]})");
        Assert.True(rgba[7] == 255, $"alpha 期望 255 实际 {rgba[7]}");
    }

    [Fact]
    public void Rle4_RunAndAbsoluteModes()
    {
        // 4×2：底行 4 个索引 0；顶行「绝对模式 3 像素 1,2,3 + 1 个索引 3」
        var pixels = new List<byte>
        {
            0x04, 0x00,             // 4×索引 0
            0x00, 0x00,             // 行结束
            0x00, 0x03, 0x12, 0x30, // 绝对模式 3 像素：0x12,0x30 → 索引 1,2,3
            0x01, 0x33,             // 1×索引 3
            0x00, 0x01,             // 位图结束
        };

        var palette = new byte[16 * 4];
        for (var i = 0; i < 16; i++)
        {
            palette[i * 4] = (byte)i;
            palette[i * 4 + 1] = (byte)i;
            palette[i * 4 + 2] = (byte)i;
        }

        var bmp = Build(4, 2, 4, 2, palette, pixels.ToArray());
        var rgba = Decode(bmp);
        // 底行（y=1）为 4 个索引 0；顶行（y=0）为索引 1,2,3,3
        AssertPixel(rgba, 4, 0, 1, 0, 0, 0);
        AssertPixel(rgba, 4, 3, 1, 0, 0, 0);
        AssertPixel(rgba, 4, 0, 0, 1, 1, 1);
        AssertPixel(rgba, 4, 1, 0, 2, 2, 2);
        AssertPixel(rgba, 4, 2, 0, 3, 3, 3);
        AssertPixel(rgba, 4, 3, 0, 3, 3, 3);
    }

    private static byte[] Build(int width, int height, int bitsPerPixel, int compression, byte[] palette, byte[] pixels, uint[]? masks = null)
    {
        var maskBytes = masks is null ? 0 : masks.Length * 4;
        var paletteOffset = 14 + 40 + maskBytes;
        var pixelOffset = paletteOffset + palette.Length;
        var fileSize = pixelOffset + pixels.Length;

        var data = new byte[fileSize];
        data[0] = (byte)'B';
        data[1] = (byte)'M';
        BitConverter.TryWriteBytes(data.AsSpan(2), fileSize);
        BitConverter.TryWriteBytes(data.AsSpan(10), pixelOffset);
        BitConverter.TryWriteBytes(data.AsSpan(14), 40);
        BitConverter.TryWriteBytes(data.AsSpan(18), width);
        BitConverter.TryWriteBytes(data.AsSpan(22), height);
        BitConverter.TryWriteBytes(data.AsSpan(26), (short)1);
        BitConverter.TryWriteBytes(data.AsSpan(28), (short)bitsPerPixel);
        BitConverter.TryWriteBytes(data.AsSpan(30), compression);
        BitConverter.TryWriteBytes(data.AsSpan(34), pixels.Length);
        if (masks is not null)
        {
            for (var i = 0; i < masks.Length; i++) BitConverter.TryWriteBytes(data.AsSpan(54 + i * 4), masks[i]);
        }

        if (palette.Length > 0)
        {
            // 调色板条目前的 colorsUsed 需要写明，否则按默认表大小裁剪
            var entries = palette.Length / 4;
            BitConverter.TryWriteBytes(data.AsSpan(46), entries);
            palette.CopyTo(data, paletteOffset);
        }

        pixels.CopyTo(data, pixelOffset);
        return data;
    }

    private static byte[] Decode(byte[] bmp)
    {
        var width = BitConverter.ToInt32(bmp, 18);
        var height = BitConverter.ToInt32(bmp, 22);
        var rgba = new byte[width * height * 4];
        Assert.True(ImageCodec.TryDecodeInto(bmp, rgba, width * 4, out var info, out var error, DecodeOptions.Default), error.ToString());
        Assert.Equal(width, info.Width);
        Assert.Equal(height, info.Height);
        return rgba;
    }

    private static void AssertPixel(byte[] rgba, int width, int x, int y, byte r, byte g, byte b)
    {
        var offset = (y * width + x) * 4;
        var actual = $"({rgba[offset]},{rgba[offset + 1]},{rgba[offset + 2]},{rgba[offset + 3]})";
        var expected = $"({r},{g},{b},255)";
        Assert.True(rgba[offset] == r && rgba[offset + 1] == g && rgba[offset + 2] == b && rgba[offset + 3] == 255,
            $"pixel({x},{y}) 期望 {expected} 实际 {actual}");
    }
}
