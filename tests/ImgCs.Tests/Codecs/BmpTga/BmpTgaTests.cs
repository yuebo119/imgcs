// BMP 与 TGA 编解码测试：与独立实现（ImageSharp）对拍 + 往返 + 显式拒绝。
using ImgCs.TestKit;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Bmp;
using SixLabors.ImageSharp.Formats.Tga;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;
using IbmpBits = SixLabors.ImageSharp.Formats.Bmp.BmpBitsPerPixel;
using ItgaBits = SixLabors.ImageSharp.Formats.Tga.TgaBitsPerPixel;
using ItgaCompression = SixLabors.ImageSharp.Formats.Tga.TgaCompression;

namespace ImgCs.Tests;

[Trait("Category", "Bmp")]
[Trait("Category", "bmp")]
public class BmpTests
{
    [Theory]
    [InlineData(IbmpBits.Pixel24)]
    [InlineData(IbmpBits.Pixel32)]
    public void DecodesReferenceEncodedBmp(IbmpBits bits)
    {
        var rgba = MakeOpaqueRgba(24, 18);
        using var image = Image.LoadPixelData<Rgba32>(rgba, 24, 18);
        using var stream = new MemoryStream();
        image.Save(stream, new BmpEncoder { BitsPerPixel = bits });
        var bmp = stream.ToArray();

        var expected = DecodeWithImageSharp(bmp);
        var destination = new byte[24 * 18 * 4];
        Assert.True(ImageCodec.TryDecodeInto(bmp, destination, 24 * 4, out var info, out var error, DecodeOptions.Default), error.ToString());
        Assert.Equal(ImageFormat.Bmp, info.Format);
        Assert.Equal(expected, destination);
    }

    [Fact]
    public void RoundTrip_FullyTransparent_KeepsAlphaZero()
    {
        // 审计修复锁定（2026-12-14）：32 位 BMP 的 A=0 曾无条件改写为 255，
        // 全透明图往返变成全不透明。解码须原样保留 alpha 字节。
        const int width = 2, height = 2;
        var rgba = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            rgba[i * 4] = 10; rgba[i * 4 + 1] = 20; rgba[i * 4 + 2] = 30; rgba[i * 4 + 3] = 0;
        }

        var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Bmp);
        var encoded = new byte[bound];
        Assert.True(ImageCodec.TryEncodeBmp(rgba, width, height, width * 4, default, encoded, out var written, out var encodeError), encodeError.ToString());

        Assert.True(ImageCodec.TryDecode(encoded.AsSpan(0, written), out var decoded, out _, out var decodeError), decodeError.ToString());
        Assert.Equal(rgba, decoded);
    }

    [Fact]
    public void DecodesBiAlphaBitfieldsBmp()
    {
        // 审计修复锁定（2026-12-14）：compression 6 曾在头解析闸被拒，56/108 字节头之外的
        // 40 字节头后置掩码形态无入口。构造 1x1、32 位、掩码紧跟头的样本。
        var bmp = new byte[70 + 4];
        bmp[0] = (byte)'B'; bmp[1] = (byte)'M';
        BitConverter.TryWriteBytes(bmp.AsSpan(2), 74);       // bfSize
        BitConverter.TryWriteBytes(bmp.AsSpan(10), 70);      // bfOffBits = 14 + 40 + 16
        BitConverter.TryWriteBytes(bmp.AsSpan(14), 40);      // biSize
        BitConverter.TryWriteBytes(bmp.AsSpan(18), 1);       // width
        BitConverter.TryWriteBytes(bmp.AsSpan(22), 1);       // height
        bmp[26] = 1;                                         // planes
        bmp[28] = 32;                                        // bit count
        BitConverter.TryWriteBytes(bmp.AsSpan(30), 6);       // BI_ALPHABITFIELDS
        BitConverter.TryWriteBytes(bmp.AsSpan(34), 4);       // sizeImage
        BitConverter.TryWriteBytes(bmp.AsSpan(54), 0x00FF0000);
        BitConverter.TryWriteBytes(bmp.AsSpan(58), 0x0000FF00);
        BitConverter.TryWriteBytes(bmp.AsSpan(62), 0x000000FF);
        BitConverter.TryWriteBytes(bmp.AsSpan(66), unchecked((int)0xFF000000));
        // 像素 BGRA 顺序：30,20,10,40
        bmp[70] = 30; bmp[71] = 20; bmp[72] = 10; bmp[73] = 40;

        Assert.True(ImageCodec.TryDecode(bmp, out var pixels, out _, out var error), error.ToString());
        Assert.Equal([10, 20, 30, 40], pixels);
    }

    [Fact]
    public void DecodesTga_OutOfRangePaletteIndex_ReturnsInvalidData()
    {
        // 审计修复锁定（2026-12-14）：调色板索引越界曾静默填黑。
        var tga = new byte[18 + 6 + 1];
        tga[1] = 1;          // colorMapType
        tga[2] = 1;          // 未压缩调色板图像
        BitConverter.TryWriteBytes(tga.AsSpan(3), 0);   // colorMapFirst
        BitConverter.TryWriteBytes(tga.AsSpan(5), 2);   // colorMapLength
        tga[7] = 24;         // 调色板条目位数
        BitConverter.TryWriteBytes(tga.AsSpan(12), 1);  // width
        BitConverter.TryWriteBytes(tga.AsSpan(14), 1);  // height
        tga[16] = 8;         // 索引位深
        tga[24] = 5;         // 索引 5 超出长度 2

        Assert.False(ImageCodec.TryDecode(tga, out _, out _, out var error));
        Assert.Equal(DecodeError.InvalidData, error);
    }

    [Fact]
    public void DecodesTenBitChannelMask_ScalesToFullRange()
    {
        // 审计修复锁定（2026-12-14）：非 5/6/8 位通道曾按右移截断。10 位掩码通道
        // 取中值 512 应缩放为约 128，最大值 1023 应为 255。
        byte[] Build(int raw)
        {
            var bmp = new byte[70 + 4];
            bmp[0] = (byte)'B'; bmp[1] = (byte)'M';
            BitConverter.TryWriteBytes(bmp.AsSpan(2), 74);
            BitConverter.TryWriteBytes(bmp.AsSpan(10), 70);
            BitConverter.TryWriteBytes(bmp.AsSpan(14), 40);
            BitConverter.TryWriteBytes(bmp.AsSpan(18), 1);
            BitConverter.TryWriteBytes(bmp.AsSpan(22), 1);
            bmp[26] = 1; bmp[28] = 32;
            BitConverter.TryWriteBytes(bmp.AsSpan(30), 3); // BI_BITFIELDS
            BitConverter.TryWriteBytes(bmp.AsSpan(34), 4);
            BitConverter.TryWriteBytes(bmp.AsSpan(54), 0x3FF00000); // R 10 位
            BitConverter.TryWriteBytes(bmp.AsSpan(58), 0x000FFC00); // G 10 位
            BitConverter.TryWriteBytes(bmp.AsSpan(62), 0x000003FF); // B 10 位
            BitConverter.TryWriteBytes(bmp.AsSpan(66), 0);
            BitConverter.TryWriteBytes(bmp.AsSpan(70), raw << 20);
            return bmp;
        }

        Assert.True(ImageCodec.TryDecode(Build(512), out var mid, out _, out var e1), e1.ToString());
        Assert.InRange(mid[0], 127, 129);

        Assert.True(ImageCodec.TryDecode(Build(1023), out var full, out _, out var e2), e2.ToString());
        Assert.Equal(255, full[0]);
    }

    [Fact]
    public void DecodesRle8Sample()
    {
        // 4×4 8 位 RLE8：调色板两项（黑、白），每行 4 个黑色像素。
        var pixelData = new List<byte>();
        for (var row = 0; row < 4; row++) pixelData.AddRange([4, 0, 0, 0]); // run 4×索引0，行结束
        pixelData.AddRange([0, 1]); // 位图结束

        var paletteOffset = 54;
        var pixelOffset = paletteOffset + 2 * 4;
        var fileSize = pixelOffset + pixelData.Count;
        var bytes = new List<byte>();
        bytes.AddRange([(byte)'B', (byte)'M']);
        bytes.AddRange(BitConverter.GetBytes(fileSize));
        bytes.AddRange(new byte[4]);
        bytes.AddRange(BitConverter.GetBytes(pixelOffset));
        bytes.AddRange(BitConverter.GetBytes(40));
        bytes.AddRange(BitConverter.GetBytes(4));
        bytes.AddRange(BitConverter.GetBytes(4));
        bytes.AddRange(BitConverter.GetBytes((short)1));
        bytes.AddRange(BitConverter.GetBytes((short)8));
        bytes.AddRange(BitConverter.GetBytes(1)); // BI_RLE8
        bytes.AddRange(BitConverter.GetBytes(0));
        bytes.AddRange(new byte[16]);
        bytes.AddRange([0, 0, 0, 0]);
        bytes.AddRange([255, 255, 255, 0]);
        bytes.AddRange(pixelData);

        var destination = new byte[4 * 4 * 4];
        Assert.True(ImageCodec.TryDecodeInto(bytes.ToArray(), destination, 16, out _, out var error, DecodeOptions.Default), error.ToString());
        for (var i = 0; i < 16; i++)
        {
            Assert.Equal(0, destination[i * 4]);
            Assert.Equal(255, destination[i * 4 + 3]);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RoundTrip_OursToImageSharp(bool force32)
    {
        var rgba = force32 ? MakeTranslucentRgba(20, 12) : MakeOpaqueRgba(20, 12);
        var bound = ImageCodec.GetMaxEncodedSize(20, 12, ImageFormat.Bmp);
        var encoded = new byte[bound];
        Assert.True(ImageCodec.TryEncodeBmp(rgba, 20, 12, 80, new BmpEncodeOptions { Force32Bit = force32 }, encoded, out var written, out var error), error.ToString());

        var reference = DecodeWithImageSharp(encoded.AsSpan(0, written).ToArray());
        Assert.Equal(rgba, reference);
    }

    [Fact]
    public void IcoHeader_IsDetectedAsIco()
    {
        // ICO：00 00 01 00。BMP/TGA 路径不得抢占；由 ICO 容器解码（ADR-012）。
        Assert.Equal(ImageFormat.Ico, ImageCodec.DetectFormat([0, 0, 1, 0, 1, 0]));
    }

    private static byte[] DecodeWithImageSharp(byte[] data)
    {
        using var image = Image.Load<Rgba32>(data);
        var pixels = new byte[image.Width * image.Height * 4];
        image.CopyPixelDataTo(pixels);
        return pixels;
    }

    internal static byte[] MakeOpaqueRgba(int width, int height)
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, width, height, 21);
        for (var i = 0; i < width * height; i++) rgba[i * 4 + 3] = 255;
        return rgba;
    }

    internal static byte[] MakeTranslucentRgba(int width, int height)
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, width, height, 22);
        for (var i = 0; i < width * height; i++) rgba[i * 4 + 3] = (byte)(128 + (i % 100));
        return rgba;
    }
}

[Trait("Category", "Tga")]
[Trait("Category", "tga")]
public class TgaTests
{
    [Theory]
    [InlineData(ItgaBits.Pixel24, ItgaCompression.None)]
    [InlineData(ItgaBits.Pixel32, ItgaCompression.None)]
    [InlineData(ItgaBits.Pixel24, ItgaCompression.RunLength)]
    [InlineData(ItgaBits.Pixel32, ItgaCompression.RunLength)]
    [InlineData(ItgaBits.Pixel8, ItgaCompression.None)]
    public void DecodesReferenceEncodedTga(ItgaBits bits, ItgaCompression compression)
    {
        var rgba = bits == ItgaBits.Pixel32 ? BmpTests.MakeTranslucentRgba(19, 13) : BmpTests.MakeOpaqueRgba(19, 13);
        using var image = Image.LoadPixelData<Rgba32>(rgba, 19, 13);
        using var stream = new MemoryStream();
        image.Save(stream, new TgaEncoder { BitsPerPixel = bits, Compression = compression });
        var tga = stream.ToArray();

        var expected = DecodeWithImageSharp(tga);
        var destination = new byte[19 * 13 * 4];
        Assert.True(ImageCodec.TryDecodeInto(tga, destination, 19 * 4, out var info, out var error, DecodeOptions.Default), error.ToString());
        Assert.Equal(ImageFormat.Tga, info.Format);

        if (bits == ItgaBits.Pixel8)
        {
            // 8 位灰度：参考解码可能做灰度展开，逐像素只比灰度通道
            for (var i = 0; i < 19 * 13; i++) Assert.Equal(expected[i * 4], destination[i * 4]);
        }
        else
        {
            Assert.Equal(expected, destination);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RoundTrip_OursToImageSharp(bool useRle)
    {
        var rgba = BmpTests.MakeOpaqueRgba(21, 11);
        var bound = ImageCodec.GetMaxEncodedSize(21, 11, ImageFormat.Tga);
        var encoded = new byte[bound];
        Assert.True(ImageCodec.TryEncodeTga(rgba, 21, 11, 84, new TgaEncodeOptions { UseRle = useRle }, encoded, out var written, out var error), error.ToString());

        var reference = DecodeWithImageSharp(encoded.AsSpan(0, written).ToArray());
        Assert.Equal(rgba, reference);
    }

    // S-9：容量不足时回填实际所需长度，按回填值分配后一次重试成功。
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TwoPassRetry_BackfillIsExactLength(bool useRle)
    {
        const int width = 17;
        const int height = 11;
        var rgba = BmpTests.MakeOpaqueRgba(width, height);
        var options = new TgaEncodeOptions { UseRle = useRle };
        var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Tga);

        Assert.False(ImageCodec.TryEncodeTga(rgba, width, height, width * 4, options, new byte[1], out var required, out var error));
        Assert.Equal(EncodeError.DestinationTooSmall, error);
        Assert.True(required > 18 && required < bound, $"回填值 {required} 应是精确长度而不是上界 {bound}");

        var exact = new byte[required];
        Assert.True(ImageCodec.TryEncodeTga(rgba, width, height, width * 4, options, exact, out var written, out var retryError), retryError.ToString());
        Assert.Equal(required, written);
    }

    [Fact]
    public void HuffmanDeltaTypes_AreExplicitlyUnsupported()
    {
        var header = new byte[18];
        header[2] = 32;
        header[12] = 1;
        header[14] = 1;
        header[16] = 24;
        Assert.False(ImageCodec.TryDecodeInto(header, new byte[4], 4, out _, out var error, DecodeOptions.Default));
        Assert.Equal(DecodeError.UnsupportedFeature, error);
    }

    [Fact]
    public void TruncatedTga_Fails()
    {
        var rgba = BmpTests.MakeOpaqueRgba(16, 16);
        var bound = ImageCodec.GetMaxEncodedSize(16, 16, ImageFormat.Tga);
        var encoded = new byte[bound];
        ImageCodec.TryEncodeTga(rgba, 16, 16, 64, TgaEncodeOptions.Default, encoded, out var written, out _);

        var destination = new byte[16 * 16 * 4];
        Assert.False(ImageCodec.TryDecodeInto(encoded.AsSpan(0, written / 3), destination, 64, out _, out var error, DecodeOptions.Default));
        Assert.NotEqual(DecodeError.None, error);
    }

    /// <summary>RLE 真彩快路径只在左上原点生效；原点标志必须改变行序而不是被忽略。</summary>
    [Theory]
    [InlineData((byte)0x20, true)]
    [InlineData((byte)0x00, false)]
    public void RleDescriptor_ControlsRowOrder(byte descriptor, bool topDown)
    {
        // 4×3、24 位、类型 10：每行一个长度为 4 的重复段，颜色按段序递增
        var tga = BuildThreeRunTga(descriptor);
        var destination = new byte[4 * 3 * 4];
        Assert.True(ImageCodec.TryDecodeInto(tga, destination, 16, out _, out var error, DecodeOptions.Default), error.ToString());

        for (var row = 0; row < 3; row++)
        {
            var sourceRow = topDown ? row : 2 - row;
            var red = (byte)(10 + sourceRow * 30);
            for (var col = 0; col < 4; col++)
            {
                var offset = (row * 4 + col) * 4;
                Assert.Equal(red, destination[offset]);
                Assert.Equal((byte)(red + 10), destination[offset + 1]);
                Assert.Equal((byte)(red + 20), destination[offset + 2]);
                Assert.Equal((byte)255, destination[offset + 3]);
            }
        }

        static byte[] BuildThreeRunTga(byte descriptor)
        {
            var data = new byte[18 + 3 * 4];
            data[2] = 10;   // 类型 10：真彩 RLE
            data[12] = 4;   // 宽
            data[14] = 3;   // 高
            data[16] = 24;  // 位深
            data[17] = descriptor;
            for (var run = 0; run < 3; run++)
            {
                var offset = 18 + run * 4;
                data[offset] = 0x83; // 重复段，长度 4
                var red = (byte)(10 + run * 30);
                data[offset + 1] = (byte)(red + 20); // B
                data[offset + 2] = (byte)(red + 10); // G
                data[offset + 3] = red;              // R
            }

            return data;
        }
    }

    /// <summary>单个 RLE 段超过行宽时必须拆到下一行，不能越界写或丢像素。</summary>
    [Fact]
    public void RleSegment_SpanningRows_IsSplit()
    {
        // 4×2、24 位、类型 10：一段长度 6 跨两行，再一段长度 2 补齐第二行
        var tga = new byte[18 + 4 + 4];
        tga[2] = 10;
        tga[12] = 4;
        tga[14] = 2;
        tga[16] = 24;
        tga[17] = 0x20;
        tga[18] = 0x85;        // 重复段，长度 6
        tga[19] = 30;          // B
        tga[20] = 20;          // G
        tga[21] = 10;          // R
        tga[22] = 0x81;        // 重复段，长度 2
        tga[23] = 60;          // B
        tga[24] = 50;          // G
        tga[25] = 40;          // R

        var destination = new byte[4 * 2 * 4];
        Assert.True(ImageCodec.TryDecodeInto(tga, destination, 16, out _, out var error, DecodeOptions.Default), error.ToString());

        // 第一行：前 4 个像素为第一段
        for (var col = 0; col < 4; col++)
        {
            Assert.Equal((byte)10, destination[col * 4]);
        }

        // 第二行：前 2 个仍为第一段，后 2 个为第二段
        Assert.Equal((byte)10, destination[16]);
        Assert.Equal((byte)10, destination[20]);
        Assert.Equal((byte)40, destination[24]);
        Assert.Equal((byte)40, destination[28]);
    }

    // P0-C05：头 18 字节原实现只写 0/1/2 与 12..17，字节 3..11 从不写，
    // 复用调用方缓冲时产物带旧内容。用例把缓冲填脏两次编码，产物必须逐字节相同。

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EncodingIntoDirtyBuffer_IsDeterministic(bool useRle)
    {
        const int width = 5;
        const int height = 3;
        var rgba = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            rgba[i * 4] = (byte)(i * 7);
            rgba[i * 4 + 1] = (byte)(i * 13);
            rgba[i * 4 + 2] = (byte)(i * 29);
            rgba[i * 4 + 3] = 255;
        }

        var options = new ImgCs.TgaEncodeOptions { UseRle = useRle };
        var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Tga);
        var buffer = new byte[bound];

        Array.Fill(buffer, (byte)0xAA);
        Assert.True(ImageCodec.TryEncodeTga(rgba, width, height, width * 4, options, buffer, out var firstWritten, out var error), error.ToString());
        var first = buffer.AsSpan(0, firstWritten).ToArray();

        Array.Fill(buffer, (byte)0x5A);
        Assert.True(ImageCodec.TryEncodeTga(rgba, width, height, width * 4, options, buffer, out var secondWritten, out _));
        Assert.Equal(firstWritten, secondWritten);
        Assert.Equal(first, buffer.AsSpan(0, secondWritten).ToArray());
    }

    private static byte[] DecodeWithImageSharp(byte[] data)
    {
        using var image = Image.Load<Rgba32>(data);
        var pixels = new byte[image.Width * image.Height * 4];
        image.CopyPixelDataTo(pixels);
        return pixels;
    }
}
