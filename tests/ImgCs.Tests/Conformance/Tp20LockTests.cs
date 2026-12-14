// TP20 复核锁定：G24 四子项的语义修复（GIF 量化上限、TGA 属性位、BMP 掩码信息、QOI 超长 RUN）。
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Conformance")]
public class Tp20LockTests
{
    [Fact]
    public void Gif_SmallPalette_DoesNotExceedRequestedColors()
    {
        // G24：少色快路径不得产出超过调用方 PaletteColors 的调色板。
        // 构造 10 色图并以 PaletteColors=4 编码：快速路径旧实现会无视上限产出 10 色，
        // 解码应成功但调色板规模由 GIF 头的全局色表标志位反映（2 的幂 ≤ 4 色 → 4 色表）。
        var rgba = new byte[16 * 16 * 4];
        for (var i = 0; i < 16 * 16; i++)
        {
            var c = i % 10;
            rgba[i * 4] = (byte)(c * 25);
            rgba[i * 4 + 1] = (byte)(c * 20);
            rgba[i * 4 + 2] = (byte)(c * 15);
            rgba[i * 4 + 3] = 255;
        }

        var gif = new byte[ImageCodec.GetMaxEncodedSize(16, 16, ImageFormat.Gif)];
        Assert.True(ImageCodec.TryEncodeGif(rgba, 16, 16, 64, new GifEncodeOptions { PaletteColors = 4 }, gif, out var written, out var error), error.ToString());
        var packed = gif[10];
        var gctSizeCode = packed & 0x07;
        Assert.Equal(1, gctSizeCode); // 2^(1+1)=4 色表，不得放大到 16 色表（code 3）
    }

    [Fact]
    public void Tga16_AttributeBitOne_IsOpaque_Zero_IsTransparent()
    {
        // G24：16 位像素 bit15 为属性/alpha 位。两像素仅 bit15 不同，解码 alpha 应分别为 0/255。
        var tga = BuildTga16([0x7C00, 0xFC00]); // 红，bit15=0 / bit15=1
        var destination = new byte[2 * 1 * 4];
        Assert.True(ImageCodec.TryDecodeInto(tga, destination, 8, out var info, out var error, DecodeOptions.Default), error.ToString());
        Assert.True(info.HasAlpha);
        Assert.Equal(0, destination[3]);
        Assert.Equal(255, destination[7]);
    }

    [Fact]
    public void Bmp16_BitfieldsAlphaMask_ReportsHasAlpha()
    {
        // G24：16 位位域带 alpha 掩码（1 位）时 Info.HasAlpha 应为 true（旧实现只认 32 位）。
        uint[] masks = [0x7C00, 0x03E0, 0x001F, 0x8000];
        var bmp = BuildBmp16Bitfields(masks);
        Assert.True(ImageCodec.TryReadInfo(bmp, out var info, out var error, DecodeOptions.Default), error.ToString());
        Assert.True(info.HasAlpha);
    }

    [Fact]
    public void Qoi_OverlongRun_IsInvalidData()
    {
        // G24：声明 2x1 像素但 RUN 长度 62 超出总像素数 → InvalidData，不得静默截断判成功。
        var qoi = BuildQoiOverlongRun();
        var destination = new byte[2 * 1 * 4];
        Assert.False(ImageCodec.TryDecodeInto(qoi, destination, 8, out _, out var error, DecodeOptions.Default));
        Assert.Equal(DecodeError.InvalidData, error);
    }

    private static byte[] BuildTga16(ushort[] pixels)
    {
        var data = new byte[18 + pixels.Length * 2];
        data[2] = 2;       // 真彩未压缩
        data[12] = (byte)pixels.Length;
        data[13] = (byte)(pixels.Length >> 8);
        data[14] = 1;
        data[16] = 16;
        data[17] = 0x21;   // 自顶向下 + 1 位属性（alpha）
        for (var i = 0; i < pixels.Length; i++)
        {
            var v = pixels[i];
            data[18 + i * 2] = (byte)v;
            data[19 + i * 2] = (byte)(v >> 8);
        }

        return data;
    }

    private static byte[] BuildBmp16Bitfields(uint[] masks)
    {
        var maskBytes = masks.Length * 4;
        var pixelOffset = 14 + 40 + maskBytes;
        var pixels = new byte[] { 0x00, 0x7C, 0x00, 0x00 }; // 1 像素 16 位红 + 行对齐填充
        var data = new byte[pixelOffset + pixels.Length];
        data[0] = (byte)'B';
        data[1] = (byte)'M';
        BitConverter.TryWriteBytes(data.AsSpan(2), data.Length);
        BitConverter.TryWriteBytes(data.AsSpan(10), pixelOffset);
        BitConverter.TryWriteBytes(data.AsSpan(14), 40);
        BitConverter.TryWriteBytes(data.AsSpan(18), 1);
        BitConverter.TryWriteBytes(data.AsSpan(22), 1);
        BitConverter.TryWriteBytes(data.AsSpan(26), (short)1);
        BitConverter.TryWriteBytes(data.AsSpan(28), (short)16);
        BitConverter.TryWriteBytes(data.AsSpan(30), 3); // BI_BITFIELDS
        BitConverter.TryWriteBytes(data.AsSpan(34), pixels.Length);
        for (var i = 0; i < masks.Length; i++) BitConverter.TryWriteBytes(data.AsSpan(54 + i * 4), masks[i]);
        pixels.CopyTo(data, pixelOffset);
        return data;
    }

    private static byte[] BuildQoiOverlongRun()
    {
        var bytes = new List<byte>();
        bytes.AddRange("qoif"u8);
        bytes.AddRange([0, 0, 0, 2]); // width 2
        bytes.AddRange([0, 0, 0, 1]); // height 1
        bytes.Add(4); // channels RGBA
        bytes.Add(0); // color space
        bytes.Add(0xC0 | 61); // QOI_OP_RUN 长度 62，超出总像素数 2
        bytes.AddRange([0, 0, 0, 0, 0, 0, 0, 1]); // 结束标记
        return bytes.ToArray();
    }
}
