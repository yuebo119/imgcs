// TIFF 编解码测试：参考实现对拍（None/LZW/Deflate/PackBits）、往返与显式拒绝。
using ImgCs.Codecs.Tiff;
using ImgCs.TestKit;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Tiff;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;
using ItiffCompression = SixLabors.ImageSharp.Formats.Tiff.Constants.TiffCompression;
using ItiffPhoto = SixLabors.ImageSharp.Formats.Tiff.Constants.TiffPhotometricInterpretation;
using ItiffBits = SixLabors.ImageSharp.Formats.Tiff.TiffBitsPerPixel;

namespace ImgCs.Tests;

[Trait("Category", "Tiff")]
[Trait("Category", "tiff")]
public class TiffTests
{
    [Theory]
    [InlineData(ItiffCompression.None)]
    [InlineData(ItiffCompression.Lzw)]
    [InlineData(ItiffCompression.Deflate)]
    [InlineData(ItiffCompression.PackBits)]
    public void DecodesReferenceEncodedTiff(ItiffCompression compression)
    {
        const int width = 31;
        const int height = 17;
        var rgba = MakeOpaqueRgba(width, height);
        using var image = Image.LoadPixelData<Rgba32>(rgba, width, height);
        using var stream = new MemoryStream();
        image.Save(stream, new TiffEncoder
        {
            Compression = compression,
            PhotometricInterpretation = ItiffPhoto.Rgb,
            BitsPerPixel = ItiffBits.Bit24,
        });
        var tiff = stream.ToArray();

        var expected = DecodeWithImageSharp(tiff);
        var destination = new byte[width * height * 4];
        Assert.True(ImageCodec.TryDecodeInto(tiff, destination, width * 4, out var info, out var error, DecodeOptions.Default), $"{compression}: {error}");
        Assert.Equal(ImageFormat.Tiff, info.Format);
        Assert.Equal(expected, destination);
    }

    [Fact]
    public void DecodesGrayscaleTiff()
    {
        const int width = 21;
        const int height = 9;
        var gray = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            var value = (byte)(i * 7);
            gray[i * 4] = value;
            gray[i * 4 + 1] = value;
            gray[i * 4 + 2] = value;
            gray[i * 4 + 3] = 255;
        }

        using var image = Image.LoadPixelData<Rgba32>(gray, width, height);
        using var stream = new MemoryStream();
        image.Save(stream, new TiffEncoder
        {
            Compression = ItiffCompression.None,
            PhotometricInterpretation = ItiffPhoto.BlackIsZero,
            BitsPerPixel = ItiffBits.Bit8,
        });
        var tiff = stream.ToArray();

        var expected = DecodeWithImageSharp(tiff);
        var destination = new byte[width * height * 4];
        Assert.True(ImageCodec.TryDecodeInto(tiff, destination, width * 4, out _, out var error, DecodeOptions.Default), error.ToString());
        Assert.Equal(expected, destination);
    }

    [Fact]
    public void RoundTrip_OursToImageSharp()
    {
        const int width = 25;
        const int height = 13;
        var rgba = MakeOpaqueRgba(width, height);
        var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Tiff);
        var encoded = new byte[bound];
        Assert.True(ImageCodec.TryEncodeTiff(rgba, width, height, width * 4, TiffEncodeOptions.Default, encoded, out var written, out var error), error.ToString());

        var reference = DecodeWithImageSharp(encoded.AsSpan(0, written).ToArray());
        Assert.Equal(rgba, reference);

        var decoded = new byte[width * height * 4];
        Assert.True(ImageCodec.TryDecodeInto(encoded.AsSpan(0, written), decoded, width * 4, out _, out var decodeError, DecodeOptions.Default), decodeError.ToString());
        Assert.Equal(rgba, decoded);
    }

    [Fact]
    public void DeflateRoundTrip_OursToOurs()
    {
        const int width = 19;
        const int height = 11;
        var rgba = MakeOpaqueRgba(width, height);
        var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Tiff);
        var encoded = new byte[bound];
        Assert.True(ImageCodec.TryEncodeTiff(rgba, width, height, width * 4, new TiffEncodeOptions { Compression = TiffCompression.Deflate }, encoded, out var written, out var error), error.ToString());
        Assert.True(ImageCodec.TryDecodeInto(encoded.AsSpan(0, written), new byte[width * height * 4], width * 4, out _, out var decodeError, DecodeOptions.Default), decodeError.ToString());
    }

    [Fact]
    public void EncodingIntoDirtyBuffer_IsDeterministic()
    {
        // P0-C08：SHORT count=1 的内联值字段原实现只写 2 字节，剩余 2 字节保留调用方缓冲的旧内容。
        const int width = 5;
        const int height = 3;
        var rgba = MakeOpaqueRgba(width, height);
        var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Tiff);
        var buffer = new byte[bound];
        var options = new TiffEncodeOptions { Compression = TiffCompression.Deflate };

        Array.Fill(buffer, (byte)0xAA);
        Assert.True(ImageCodec.TryEncodeTiff(rgba, width, height, width * 4, options, buffer, out var firstWritten, out var error), error.ToString());
        var first = buffer.AsSpan(0, firstWritten).ToArray();

        Array.Fill(buffer, (byte)0x5A);
        Assert.True(ImageCodec.TryEncodeTiff(rgba, width, height, width * 4, options, buffer, out var secondWritten, out _));
        Assert.Equal(firstWritten, secondWritten);
        Assert.Equal(first, buffer.AsSpan(0, secondWritten).ToArray());
    }

    [Fact]
    public void DeflateEncode_WhiteNoise_FitsMaxEncodedSize()
    {
        // 回归（2026-11-19）：Deflate 档白噪膨胀（1920×1080 实测产物 7.78 MB 曾超旧上界 w×h×3+常数 6.22 MB，靠池桶对齐掩盖）。
        const int width = 1920;
        const int height = 1080;
        var rgba = TestCorpus.Build(TestCorpusProfile.WhiteNoise, width, height, 1);
        var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Tiff);
        var encoded = new byte[bound];
        Assert.True(ImageCodec.TryEncodeTiff(rgba, width, height, width * 4, new TiffEncodeOptions { Compression = TiffCompression.Deflate }, encoded, out var written, out var error), error.ToString());
        Assert.InRange(written, 1, bound);
    }

    [Fact]
    public void BigTiffMagic_WithShortHeader_IsTruncated()
    {
        // ADR-020 起 BigTIFF 受支持；只给 8 字节头（BigTIFF 头需 16 字节）应报 Truncated，
        // 不再是 UnsupportedFeature。
        var header = new byte[] { 0x49, 0x49, 0x2B, 0x00, 0x08, 0x00, 0x00, 0x00 };
        Assert.False(ImageCodec.TryDecodeInto(header, new byte[16], 16, out _, out var error, DecodeOptions.Default));
        Assert.Equal(DecodeError.Truncated, error);
    }

    [Fact]
    public void MultiPage_IsRejected()
    {
        // 手工构造双页 TIFF：第一个 IFD 的 next 指向第二个 IFD。
        var tiff = BuildMinimalTiff(nextIfdOffset: 200);
        Assert.False(ImageCodec.TryDecodeInto(tiff, new byte[4 * 4], 16, out _, out var error, DecodeOptions.Default));
        Assert.Equal(DecodeError.UnsupportedFeature, error);
    }

    [Fact]
    public void CyclicIfdChain_FailsInBoundedSteps()
    {
        // P0-A10：环状 IFD 链会让页计数无界循环（逐页重解析 O(n²)）。
        var tiff = BuildCyclicTiff();
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        Assert.False(ImageCodec.TryReadPageCount(tiff, out _, out var error));
        Assert.Equal(DecodeError.InvalidData, error);
        Assert.True(stopwatch.ElapsedMilliseconds < 5000, $"环状 IFD 未在有限步内失败（{stopwatch.ElapsedMilliseconds} ms）");
    }

    /// <summary>构造首 IFD 的 next 指向 IFD1、IFD1 的 next 指回首 IFD 的环状流。</summary>
    private static byte[] BuildCyclicTiff()
    {
        const int ifd1Offset = 140;
        var minimal = BuildMinimalTiff();
        var tiff = new byte[ifd1Offset + 2 + 12 + 4];
        minimal.CopyTo(tiff, 0);
        // BuildMinimalTiff 为 10 项：next 指针位于 8 + 2 + 10*12
        BitConverter.GetBytes(ifd1Offset).CopyTo(tiff, 8 + 2 + 10 * 12);
        BitConverter.GetBytes((ushort)1).CopyTo(tiff, ifd1Offset);
        _ = Entry(tiff, ifd1Offset + 2, 256, 3, 1, 1);
        BitConverter.GetBytes(8).CopyTo(tiff, ifd1Offset + 2 + 12);
        return tiff;
    }

    [Fact]
    public void OrientationOtherThanOne_DecodesRawAndReportsOrientation()
    {
        // ADR-036：不再在解析阶段拒绝 Orientation 2..8；默认按原存储方向解码并在 ImageInfo 报告方向。
        var tiff = BuildMinimalTiff(orientation: 2);
        var destination = new byte[4];
        Assert.True(ImageCodec.TryDecodeInto(tiff, destination, 4, out var info, out var error, DecodeOptions.Default), error.ToString());
        Assert.Equal(2, info.Orientation);
        Assert.Equal(1, info.Width);
        Assert.Equal(1, info.Height);
        Assert.Equal(new byte[] { 200, 100, 50, 255 }, destination);
    }

    // P0-A08：条带数不足时原实现解码成功、底部行保持未写。
    // 畸形样本（高 10000 / RowsPerStrip=1 / 只给 1 条带）与合法反例（条带多于所需仍成功）成对。

    [Fact]
    public void MissingStrips_ReturnsInvalidData()
    {
        const int height = 10000;
        var tiff = BuildStripTiff(height, rowsPerStrip: 1, stripCount: 1);
        var destination = new byte[height * 4];

        Assert.False(ImageCodec.TryDecodeInto(tiff, destination, 4, out _, out var error, DecodeOptions.Default));
        Assert.Equal(DecodeError.InvalidData, error);
    }

    [Fact]
    public void ExtraStrips_AreAllowed()
    {
        // 合法边界：条带数多于 ceil(height / RowsPerStrip) 不报错（多出的条带不被读取）。
        const int height = 4;
        var tiff = BuildStripTiff(height, rowsPerStrip: 2, stripCount: 3);
        var destination = new byte[height * 4];

        Assert.True(ImageCodec.TryDecodeInto(tiff, destination, 4, out _, out var error, DecodeOptions.Default), error.ToString());
        Assert.Equal(255, destination[3]); // 首像素 alpha
    }

    /// <summary>手工构造 1×height RGB 未压缩 TIFF：条带数与 RowsPerStrip 可独立指定。</summary>
    private static byte[] BuildStripTiff(int height, int rowsPerStrip, int stripCount)
    {
        const int entryCount = 9;
        const int ifdOffset = 8;
        var entryBytes = 2 + entryCount * 12 + 4;
        var pixelOffset = ifdOffset + entryBytes;
        var pixelBytes = 3 * height;
        var data = new byte[pixelOffset + pixelBytes];
        data[0] = (byte)'I';
        data[1] = (byte)'I';
        data[2] = 42;
        data[3] = 0;
        BitConverter.GetBytes(ifdOffset).CopyTo(data, 4);

        // 每条带偏移指向同一段像素数据：条带数校验只关心数量与偏移合法性。
        var offsetsStart = pixelOffset + pixelBytes;
        data = new byte[offsetsStart + stripCount * 4];
        data[0] = (byte)'I';
        data[1] = (byte)'I';
        data[2] = 42;
        data[3] = 0;
        BitConverter.GetBytes(ifdOffset).CopyTo(data, 4);

        BitConverter.GetBytes((ushort)entryCount).CopyTo(data, ifdOffset);
        var cursor = ifdOffset + 2;
        cursor = Entry(data, cursor, 256, 3, 1, 1);            // width
        cursor = Entry(data, cursor, 257, 3, 1, height);       // height
        cursor = Entry(data, cursor, 258, 3, 1, 8);            // bits
        cursor = Entry(data, cursor, 259, 3, 1, 1);            // none
        cursor = Entry(data, cursor, 262, 3, 1, 2);            // RGB
        cursor = Entry(data, cursor, 273, 4, stripCount, offsetsStart); // strip offsets（数组在像素之后）
        cursor = Entry(data, cursor, 277, 3, 1, 3);            // samples
        cursor = Entry(data, cursor, 278, 4, 1, rowsPerStrip); // rows per strip
        cursor = Entry(data, cursor, 279, 4, stripCount, offsetsStart); // byte counts（数组共用位置，仅数量参与校验）
        BitConverter.GetBytes(0).CopyTo(data, cursor);

        for (var i = 0; i < stripCount; i++)
        {
            BitConverter.GetBytes(pixelOffset).CopyTo(data, offsetsStart + i * 4);
        }

        for (var i = 0; i < height; i++)
        {
            data[pixelOffset + i * 3] = 200;
            data[pixelOffset + i * 3 + 1] = 100;
            data[pixelOffset + i * 3 + 2] = 50;
        }

        return data;
    }

    [Theory]
    [InlineData(64, 64)] // 单 tile，边缘裁剪
    [InlineData(300, 200)] // 多 tile 非整除边缘
    [InlineData(512, 512)] // 整除多 tile
    public void DecodesHandBuiltTiledTiff(int width, int height)
    {
        // 平铺流由 TiledTiffWriter 手工构造（参照编码器只写条带），解码产物须与源像素逐字节一致。
        var rgba = MakeOpaqueRgba(width, height);
        var tiff = TiledTiffWriter.Write(rgba, width, height);

        var destination = new byte[width * height * 4];
        Assert.True(ImageCodec.TryDecodeInto(tiff, destination, width * 4, out var info, out var error, DecodeOptions.Default), $"{width}x{height}: {error}");
        Assert.Equal(ImageFormat.Tiff, info.Format);
        Assert.Equal(width, info.Width);
        Assert.Equal(height, info.Height);
        Assert.Equal(8, info.BitsPerChannel);
        Assert.Equal(rgba, destination);
    }

    [Fact]
    public void TiledAndStripsOfSamePixelsDecodeIdentically()
    {
        // 平铺只改数据组织不改像素：同源像素的平铺流与条带流解码产物须一致。
        const int width = 96;
        const int height = 80;
        var rgba = MakeOpaqueRgba(width, height);
        using var image = Image.LoadPixelData<Rgba32>(rgba, width, height);
        using var stream = new MemoryStream();
        image.Save(stream, new TiffEncoder
        {
            Compression = ItiffCompression.None,
            PhotometricInterpretation = ItiffPhoto.Rgb,
            BitsPerPixel = ItiffBits.Bit24,
        });
        var tiled = TiledTiffWriter.Write(rgba, width, height);
        Assert.Equal(DecodeWithImageSharp(stream.ToArray()), DecodeWithImageSharp(tiled));
    }

    private static byte[] MakeOpaqueRgba(int width, int height)
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 31);
        for (var i = 0; i < width * height; i++) rgba[i * 4 + 3] = 255;
        return rgba;
    }

    private static byte[] DecodeWithImageSharp(byte[] data)
    {
        using var image = Image.Load<Rgba32>(data);
        var pixels = new byte[image.Width * image.Height * 4];
        image.CopyPixelDataTo(pixels);
        return pixels;
    }

    /// <summary>手工构造 1×1 RGB 未压缩 TIFF，指定 next IFD 与 Orientation。</summary>
    private static byte[] BuildMinimalTiff(int nextIfdOffset = 0, int orientation = 1)
    {
        const int entryCount = 10;
        var ifdOffset = 8;
        var ifdBytes = 2 + entryCount * 12 + 4;
        var pixelOffset = ifdOffset + ifdBytes;
        var data = new byte[pixelOffset + 3];
        data[0] = (byte)'I';
        data[1] = (byte)'I';
        data[2] = 42;
        data[3] = 0;
        BitConverter.GetBytes(ifdOffset).CopyTo(data, 4);

        BitConverter.GetBytes((ushort)entryCount).CopyTo(data, ifdOffset);
        var cursor = ifdOffset + 2;
        cursor = Entry(data, cursor, 256, 3, 1, 1);   // width
        cursor = Entry(data, cursor, 257, 3, 1, 1);   // height
        cursor = Entry(data, cursor, 258, 3, 1, 8);   // bits
        cursor = Entry(data, cursor, 259, 3, 1, 1);   // none
        cursor = Entry(data, cursor, 262, 3, 1, 2);   // RGB
        cursor = Entry(data, cursor, 273, 4, 1, pixelOffset);
        cursor = Entry(data, cursor, 277, 3, 1, 3);   // samples
        cursor = Entry(data, cursor, 278, 3, 1, 1);   // rows per strip
        cursor = Entry(data, cursor, 279, 4, 1, 3);   // byte counts
        cursor = Entry(data, cursor, 274, 3, 1, orientation); // orientation

        // next IFD 指针紧跟条目区（多页拒绝与方向解码用例不得混用同一条件）
        BitConverter.GetBytes(nextIfdOffset).CopyTo(data, cursor);

        data[pixelOffset] = 200;
        data[pixelOffset + 1] = 100;
        data[pixelOffset + 2] = 50;
        return data;
    }

    private static int Entry(byte[] data, int offset, ushort tag, ushort type, int count, int value)
    {
        BitConverter.GetBytes(tag).CopyTo(data, offset);
        BitConverter.GetBytes(type).CopyTo(data, offset + 2);
        BitConverter.GetBytes(count).CopyTo(data, offset + 4);
        if (type == 3 && count == 1) BitConverter.GetBytes((ushort)value).CopyTo(data, offset + 8);
        else BitConverter.GetBytes(value).CopyTo(data, offset + 8);
        return offset + 12;
    }
}
