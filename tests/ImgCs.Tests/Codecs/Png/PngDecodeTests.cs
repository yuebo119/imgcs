using System.Buffers.Binary;
using ImgCs.Codecs.Png.Kernels;
using ImgCs.Core;
using ImgCs.TestKit;
using SixLabors.ImageSharp.Formats.Png;
using IpColorType = SixLabors.ImageSharp.Formats.Png.PngColorType;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Png")]
[Trait("Category", "png")]
public class PngDecodeTests
{
    [Fact]
    public void PlteAfterIdat_ReturnsInvalidData()
    {
        // 审计修复锁定（2026-12-14）：PLTE 只允许在 IHDR 之后、首个 IDAT 之前出现。
        var png = PngFixtures.Encode(4, 4, IpColorType.Palette, PngBitDepth.Bit8, PngInterlaceMode.None);
        var plte = new byte[6];
        plte[3] = plte[4] = plte[5] = 255;
        var withLatePlte = InsertBeforeIend(png, "PLTE", plte);

        Assert.False(ImageCodec.TryDecode(withLatePlte, out _, out _, out var error));
        Assert.Equal(DecodeError.InvalidData, error);
    }

    [Fact]
    public void TrnsOnAlphaColorType_ReturnsInvalidData()
    {
        // 带 alpha 的颜色类型（6）不得出现 tRNS。
        var png = PngFixtures.Encode(4, 4, IpColorType.RgbWithAlpha, PngBitDepth.Bit8, PngInterlaceMode.None);
        var withTrns = InsertBeforeIend(png, "tRNS", [0, 0, 0, 0, 0, 0]);

        Assert.False(ImageCodec.TryDecode(withTrns, out _, out _, out var error));
        Assert.Equal(DecodeError.InvalidData, error);
    }

    [Fact]
    public void DecodesWithZeroLengthIdatChunk()
    {
        // 审计修复锁定（2026-12-14）：零长 IDAT 曾判 InvalidData，宽松解码器应跳过。
        var png = PngFixtures.Encode(8, 8, IpColorType.RgbWithAlpha, PngBitDepth.Bit8, PngInterlaceMode.None);
        var withEmpty = InsertBeforeIend(png, "IDAT", []);

        Assert.True(ImageCodec.TryDecode(withEmpty, out var pixels, out _, out var error), error.ToString());
        Assert.Equal(8 * 8 * 4, pixels.Length);
    }

    private static byte[] InsertBeforeIend(byte[] png, string type, byte[] payload)
    {
        var iend = -1;
        for (var i = 8; i + 8 <= png.Length;)
        {
            var length = (png[i] << 24) | (png[i + 1] << 16) | (png[i + 2] << 8) | png[i + 3];
            if (png[i + 4] == 'I' && png[i + 5] == 'E' && png[i + 6] == 'N' && png[i + 7] == 'D') { iend = i; break; }
            i += 12 + length;
        }

        if (iend < 0) throw new InvalidOperationException("PNG 缺少 IEND");

        var t = System.Text.Encoding.ASCII.GetBytes(type);
        var chunk = new byte[12 + payload.Length];
        BinaryPrimitives.WriteUInt32BigEndian(chunk, (uint)payload.Length);
        t.CopyTo(chunk, 4);
        payload.CopyTo(chunk, 8);
        var crcData = new byte[4 + payload.Length];
        t.CopyTo(crcData, 0);
        payload.CopyTo(crcData, 4);
        var crc = 0xFFFFFFFFu;
        foreach (var b in crcData)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }

        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(8 + payload.Length), ~crc);

        var result = new byte[png.Length + chunk.Length];
        png.AsSpan(0, iend).CopyTo(result);
        chunk.CopyTo(result, iend);
        png.AsSpan(iend).CopyTo(result.AsSpan(iend + chunk.Length));
        return result;
    }

    [Theory]
    [InlineData(IpColorType.RgbWithAlpha, PngBitDepth.Bit8, PngInterlaceMode.None)]
    [InlineData(IpColorType.Rgb, PngBitDepth.Bit8, PngInterlaceMode.None)]
    [InlineData(IpColorType.Grayscale, PngBitDepth.Bit8, PngInterlaceMode.None)]
    [InlineData(IpColorType.GrayscaleWithAlpha, PngBitDepth.Bit8, PngInterlaceMode.None)]
    [InlineData(IpColorType.Palette, PngBitDepth.Bit8, PngInterlaceMode.None)]
    [InlineData(IpColorType.Rgb, PngBitDepth.Bit16, PngInterlaceMode.None)]
    [InlineData(IpColorType.Grayscale, PngBitDepth.Bit16, PngInterlaceMode.None)]
    [InlineData(IpColorType.RgbWithAlpha, PngBitDepth.Bit8, PngInterlaceMode.Adam7)]
    [InlineData(IpColorType.Rgb, PngBitDepth.Bit8, PngInterlaceMode.Adam7)]
    public void DecodesAllMatrixVariants_MatchingReferenceDecoder(IpColorType colorType, PngBitDepth bitDepth, PngInterlaceMode interlace)
    {
        var png = PngFixtures.Encode(32, 24, colorType, bitDepth, interlace);
        var expected = PngFixtures.DecodeWithImageSharp(png);

        var destination = new byte[32 * 24 * 4];
        Assert.True(ImageCodec.TryDecodeInto(png, destination, 32 * 4, out var info, out var error, DecodeOptions.Default), error.ToString());

        Assert.Equal(ImageFormat.Png, info.Format);
        Assert.Equal(32, info.Width);
        Assert.Equal(24, info.Height);
        Assert.Equal(expected, destination);
    }

    [Theory]
    [InlineData(PngBitDepth.Bit1)]
    [InlineData(PngBitDepth.Bit2)]
    [InlineData(PngBitDepth.Bit4)]
    public void LowBitDepthGrayscale_NormalizesToEightBit(PngBitDepth bitDepth)
    {
        var png = PngFixtures.Encode(16, 16, IpColorType.Grayscale, bitDepth);
        var expected = PngFixtures.DecodeWithImageSharp(png);

        var destination = new byte[16 * 16 * 4];
        Assert.True(ImageCodec.TryDecodeInto(png, destination, 16 * 4, out _, out var error, DecodeOptions.Default), error.ToString());
        Assert.Equal(expected, destination);
    }

    [Fact]
    public void SixteenBitGray_NormalizationMatchesRequirement()
    {
        // FR-D-08：(v*255+32767)/65535。构造 16 位灰度 PNG 校验阶梯值。
        var png = PngFixtures.Encode(8, 8, IpColorType.Grayscale, PngBitDepth.Bit16);
        var expected = PngFixtures.DecodeWithImageSharp(png);
        var destination = new byte[8 * 8 * 4];
        Assert.True(ImageCodec.TryDecodeInto(png, destination, 8 * 4, out _, out var error, DecodeOptions.Default), error.ToString());

        for (var i = 0; i < 8 * 8; i++)
        {
            Assert.Equal(expected[i * 4], destination[i * 4]);
            Assert.Equal(255, destination[i * 4 + 3]);
        }
    }

    [Fact]
    public void TruncatedInput_FailsWithoutException()
    {
        var png = PngFixtures.Encode(32, 24);
        foreach (var fraction in new[] { 0.1, 0.5, 0.9 })
        {
            var cut = (int)(png.Length * fraction);
            var destination = new byte[32 * 24 * 4];
            Assert.False(ImageCodec.TryDecodeInto(png.AsSpan(0, cut), destination, 32 * 4, out _, out var error, DecodeOptions.Default));
            Assert.NotEqual(DecodeError.None, error);
        }
    }

    [Fact]
    public void SplitIdatChunks_DecodeLikeSingleChunk()
    {
        var png = PngFixtures.Encode(32, 24, IpColorType.RgbWithAlpha);
        var expected = new byte[32 * 24 * 4];
        Assert.True(ImageCodec.TryDecodeInto(png, expected, 32 * 4, out _, out var originalError, DecodeOptions.Default), originalError.ToString());

        using var output = new MemoryStream();
        output.Write(png.AsSpan(0, 8));
        var position = 8;
        while (position < png.Length)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(position, 4));
            var type = png.AsSpan(position + 4, 4);
            var payload = png.AsSpan(position + 8, length);
            if (type.SequenceEqual("IDAT"u8))
            {
                var split = length / 2;
                WriteChunk(output, type, payload[..split]);
                WriteChunk(output, type, payload[split..]);
            }
            else
            {
                WriteChunk(output, type, payload);
            }

            position += length + 12;
        }

        var actual = new byte[expected.Length];
        Assert.True(ImageCodec.TryDecodeInto(output.ToArray(), actual, 32 * 4, out _, out var error, DecodeOptions.Default), error.ToString());
        Assert.Equal(expected, actual);
    }

    private static void WriteChunk(Stream output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> payload)
    {
        Span<byte> length = stackalloc byte[4];
        Span<byte> crc = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, payload.Length);
        BinaryPrimitives.WriteUInt32BigEndian(crc, Crc32.Compute(type, payload));
        output.Write(length);
        output.Write(type);
        output.Write(payload);
        output.Write(crc);
    }

    [Fact]
    public void CorruptedCrc_Fails()
    {
        var png = PngFixtures.Encode(32, 24);
        // 翻转 IHDR 数据中的一个字节，使 CRC 不符。
        png[20] ^= 0xFF;
        var destination = new byte[32 * 24 * 4];
        Assert.False(ImageCodec.TryDecodeInto(png, destination, 32 * 4, out _, out var error, DecodeOptions.Default));
        Assert.NotEqual(DecodeError.None, error);
    }

    [Fact]
    public void BadSignature_Fails()
    {
        var destination = new byte[64];
        Assert.False(ImageCodec.TryDecodeInto([1, 2, 3, 4, 5, 6, 7, 8, 9], destination, 8, out _, out var error, DecodeOptions.Default));
        Assert.Equal(DecodeError.InvalidSignature, error);
    }

    [Fact]
    public void UnfilterThreeTiers_ProduceIdenticalBytes()
    {
        var random = new Random(7);
        var row = new byte[256];
        var previous = new byte[256];
        random.NextBytes(row);
        random.NextBytes(previous);

        foreach (var filter in new byte[] { 0, 1, 2, 3, 4 })
        {
            foreach (var bytesPerPixel in new[] { 1, 3, 4 })
            {
                var scalar = new byte[256];
                var v128 = new byte[256];
                var v256 = new byte[256];
                Unfilter.Scalar(filter, bytesPerPixel, row, previous, scalar);
                Unfilter.Vector128(filter, bytesPerPixel, row, previous, v128);
                Unfilter.Vector256(filter, bytesPerPixel, row, previous, v256);
                Assert.Equal(scalar, v128);
                Assert.Equal(scalar, v256);
            }
        }
    }

    [Fact]
    public void ReadInfo_WorksWithoutFullDecode()
    {
        var png = PngFixtures.Encode(48, 20, IpColorType.RgbWithAlpha);
        Assert.True(ImageCodec.TryReadInfo(png, out var info, out var error, DecodeOptions.Default), error.ToString());
        Assert.Equal(48, info.Width);
        Assert.Equal(20, info.Height);
        Assert.Equal(ImageFormat.Png, info.Format);
    }

    // P0-A01：PLTE 只校验长度与整除，不校验条目数覆盖实际像素索引。
    // 畸形样本（1 条目 + 索引 255）与合法反例（1 条目 + 索引 0）成对，防止守卫过严。

    [Fact]
    public void PaletteIndexBeyondPlte_ReturnsInvalidData()
    {
        var png = BuildPalettePng(width: 2, height: 1, palette: [10, 20, 30], index: 255);
        var destination = new byte[2 * 4];

        Assert.False(ImageCodec.TryDecodeInto(png, destination, 8, out _, out var error, DecodeOptions.Default), "越界索引必须失败而不是抛异常");
        Assert.Equal(DecodeError.InvalidData, error);
    }

    [Fact]
    public void PaletteIndexWithinPlte_Decodes()
    {
        var png = BuildPalettePng(width: 2, height: 1, palette: [10, 20, 30], index: 0);
        var destination = new byte[2 * 4];

        Assert.True(ImageCodec.TryDecodeInto(png, destination, 8, out _, out var error, DecodeOptions.Default), error.ToString());
        Assert.Equal(new byte[] { 10, 20, 30, 255, 10, 20, 30, 255 }, destination);
    }

    /// <summary>手工构造调色板 PNG：每像素同一索引、None 滤波，用于索引边界样本。</summary>
    private static byte[] BuildPalettePng(int width, int height, byte[] palette, byte index)
    {
        var rowBytes = 1 + width;
        var raw = new byte[height * rowBytes];
        for (var y = 0; y < height; y++)
        {
            raw[y * rowBytes] = 0; // filter: None
            for (var x = 0; x < width; x++) raw[y * rowBytes + 1 + x] = index;
        }

        using var compressed = new MemoryStream();
        using (var zlib = new System.IO.Compression.ZLibStream(compressed, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(raw);
        }

        using var png = new MemoryStream();
        png.Write(PngTestWriter.Signature);
        var ihdr = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr, (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(4), (uint)height);
        ihdr[8] = 8; // bit depth
        ihdr[9] = 3; // palette
        PngTestWriter.WriteChunk(png, "IHDR"u8, ihdr);
        PngTestWriter.WriteChunk(png, "PLTE"u8, palette);
        PngTestWriter.WriteChunk(png, "IDAT"u8, compressed.ToArray());
        PngTestWriter.WriteChunk(png, "IEND"u8, ReadOnlySpan<byte>.Empty);
        return png.ToArray();
    }
}
