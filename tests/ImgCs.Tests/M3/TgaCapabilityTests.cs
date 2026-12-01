// TGA 能力矩阵补充用例：调色板类型 1 与 RLE 调色板类型 9。
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Tga")]
[Trait("Category", "tga")]
public class TgaCapabilityTests
{
    [Fact]
    public void ColorMapped_Type1()
    {
        var tga = Build(colorMapped: true, rle: false, topLeft: true);
        var rgba = Decode(tga, 4, 2);
        // 顶行索引 0..3 → 黑、红、绿、蓝；底行全部索引 1（红）
        AssertPixel(rgba, 4, 0, 0, 0, 0, 0);
        AssertPixel(rgba, 4, 1, 0, 255, 0, 0);
        AssertPixel(rgba, 4, 2, 0, 0, 255, 0);
        AssertPixel(rgba, 4, 3, 0, 0, 0, 255);
        AssertPixel(rgba, 4, 0, 1, 255, 0, 0);
    }

    [Fact]
    public void ColorMapped_Rle_Type9()
    {
        var tga = Build(colorMapped: true, rle: true, topLeft: true);
        var rgba = Decode(tga, 4, 2);
        AssertPixel(rgba, 4, 0, 0, 255, 0, 0);
        AssertPixel(rgba, 4, 3, 0, 255, 0, 0);
        AssertPixel(rgba, 4, 0, 1, 0, 0, 0);
        AssertPixel(rgba, 4, 3, 1, 0, 0, 255);
    }

    [Fact]
    public void BottomLeftOrigin_IsFlipped()
    {
        var tga = Build(colorMapped: true, rle: false, topLeft: false);
        var rgba = Decode(tga, 4, 2);
        // 文件先写底行（索引 0..3），描述符未置顶行标志时输出应翻转
        AssertPixel(rgba, 4, 0, 1, 0, 0, 0);
        AssertPixel(rgba, 4, 1, 1, 255, 0, 0);
        AssertPixel(rgba, 4, 0, 0, 255, 0, 0);
    }

    private static byte[] Build(bool colorMapped, bool rle, bool topLeft)
    {
        _ = colorMapped;
        var header = new byte[18];
        header[1] = 1; // 有调色板
        header[2] = (byte)(rle ? 9 : 1);
        header[5] = 4; // 4 个调色板项
        header[7] = 24; // 每项 24 位
        header[12] = 4;
        header[14] = 2;
        header[16] = 8; // 索引 8 位
        header[17] = (byte)(topLeft ? 0x20 : 0x00);

        var palette = new byte[]
        {
            0, 0, 0,       // 黑
            0, 0, 255,     // 红（BGR）
            0, 255, 0,     // 绿
            255, 0, 0,     // 蓝
        };

        var pixels = new List<byte>();
        if (rle)
        {
            pixels.AddRange([0x83, 0x01]);           // 顶行：4 个索引 1（红）
            pixels.AddRange([0x03, 0x00, 0x01, 0x02, 0x03]); // 底行：原始 4 像素
        }
        else
        {
            pixels.AddRange([0, 1, 2, 3]);
            pixels.AddRange([1, 1, 1, 1]);
        }

        var result = new byte[18 + palette.Length + pixels.Count];
        header.CopyTo(result, 0);
        palette.CopyTo(result, 18);
        pixels.CopyTo(result, 18 + palette.Length);
        return result;
    }

    private static byte[] Decode(byte[] tga, int width, int height)
    {
        var rgba = new byte[width * height * 4];
        Assert.True(ImageCodec.TryDecodeInto(tga, rgba, width * 4, out var info, out var error, DecodeOptions.Default), error.ToString());
        Assert.Equal(width, info.Width);
        Assert.Equal(height, info.Height);
        return rgba;
    }

    private static void AssertPixel(byte[] rgba, int width, int x, int y, byte r, byte g, byte b)
    {
        var offset = (y * width + x) * 4;
        var actual = $"({rgba[offset]},{rgba[offset + 1]},{rgba[offset + 2]},{rgba[offset + 3]})";
        Assert.True(rgba[offset] == r && rgba[offset + 1] == g && rgba[offset + 2] == b && rgba[offset + 3] == 255,
            $"pixel({x},{y}) 期望 ({r},{g},{b},255) 实际 {actual}");
    }
}
