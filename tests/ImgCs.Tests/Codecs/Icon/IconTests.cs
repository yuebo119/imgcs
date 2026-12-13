using System.Buffers.Binary;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Ico")]
[Trait("Category", "ico")]
public class IcoTests
{
    [Fact]
    public void ThirtyTwoBitDib_DecodesRgba_AndFlipsRows()
    {
        // 2x2，逻辑行 0 为红、行 1 为蓝；DIB 自底向上存储，解码必须翻回来。
        var payload = BuildDib(2, 2, 32, (x, y) => y == 0 ? (255, 0, 0, 255) : (0, 0, 255, 128));
        var ico = WrapIcon(payload, 2, 2);

        Assert.True(ImageCodec.TryDecode(ico, out var rgba, out var info, out var error), error.ToString());
        Assert.Equal(ImageFormat.Ico, info.Format);
        Assert.Equal(2, info.Width);
        Assert.Equal(2, info.Height);
        Assert.Equal(new byte[] { 255, 0, 0, 255 }, rgba[..4]);
        Assert.Equal(new byte[] { 0, 0, 255, 128 }, rgba[8..12]);
    }

    [Fact]
    public void TwentyFourBitDib_AndMaskBecomesTransparent()
    {
        // 2x1：左像素不透明，右像素 AND 掩码置位，alpha 必须为 0。
        var payload = BuildDib(2, 1, 24, (x, y) => x == 0 ? (10, 20, 30, 255) : (40, 50, 60, 255), transparent: [false, true]);
        var ico = WrapIcon(payload, 2, 1);

        Assert.True(ImageCodec.TryDecode(ico, out var rgba, out _, out var error), error.ToString());
        Assert.Equal(new byte[] { 10, 20, 30, 255 }, rgba[..4]);
        Assert.Equal(new byte[] { 40, 50, 60, 0 }, rgba[4..8]);
    }

    [Fact]
    public void EightBitPalette_DecodesIndexed()
    {
        var payload = BuildDib(2, 1, 8, (x, y) => x == 0 ? (0, 0, 0, 255) : (255, 255, 255, 255), paletteIndex: (x, y) => x);
        var ico = WrapIcon(payload, 2, 1);

        Assert.True(ImageCodec.TryDecode(ico, out var rgba, out _, out var error), error.ToString());
        Assert.Equal(new byte[] { 0, 0, 0, 255 }, rgba[..4]);
        Assert.Equal(new byte[] { 255, 255, 255, 255 }, rgba[4..8]);
    }

    [Fact]
    public void OneBitBitmap_DecodesTwoColors()
    {
        var payload = BuildDib(2, 1, 1, (x, y) => x == 0 ? (0, 0, 0, 255) : (255, 255, 255, 255), paletteIndex: (x, y) => x);
        var ico = WrapIcon(payload, 2, 1);

        Assert.True(ImageCodec.TryDecode(ico, out var rgba, out _, out var error), error.ToString());
        Assert.Equal(new byte[] { 0, 0, 0, 255 }, rgba[..4]);
        Assert.Equal(new byte[] { 255, 255, 255, 255 }, rgba[4..8]);
    }

    [Fact]
    public void PngEntry_RoundTripsThroughFacade()
    {
        var source = BuildRgba(4, 3);
        var bound = ImageCodec.GetMaxEncodedSize(4, 3, ImageFormat.Ico);
        var product = new byte[bound];
        Assert.True(ImageCodec.TryEncodeIco(source, 4, 3, 4 * 4, product, out var written, out var error), error.ToString());

        Assert.Equal(ImageFormat.Ico, ImageCodec.DetectFormat(product.AsSpan(0, written)));
        Assert.True(ImageCodec.TryDecode(product.AsSpan(0, written), out var decoded, out var info, out var decodeError), decodeError.ToString());
        Assert.Equal(4, info.Width);
        Assert.Equal(3, info.Height);
        Assert.Equal(source, decoded);
    }

    [Fact]
    public void ThirtyTwoBitDib_AllZeroAlpha_FallsBackToAndMask()
    {
        // TP06：alpha 全 0 的合法 32 位图标靠 AND 掩码表达透明，未置位像素不得全透明。
        var payload = BuildDib(2, 1, 32, (x, y) => x == 0 ? (10, 20, 30, 0) : (40, 50, 60, 0), transparent: [false, true]);
        var ico = WrapIcon(payload, 2, 1);

        Assert.True(ImageCodec.TryDecode(ico, out var rgba, out _, out var error), error.ToString());
        Assert.Equal(new byte[] { 10, 20, 30, 255 }, rgba[..4]);
        Assert.Equal(new byte[] { 40, 50, 60, 0 }, rgba[4..8]);
    }

    [Fact]
    public void MultiSize_PicksLargestEntry()
    {
        var small = BuildDib(1, 1, 32, (x, y) => (1, 2, 3, 255));
        var large = BuildDib(2, 2, 32, (x, y) => (4, 5, 6, 255));
        var ico = WrapMulti([(small, 1, 1), (large, 2, 2)]);

        Assert.True(ImageCodec.TryReadInfo(ico, out var info, out var error), error.ToString());
        Assert.Equal(2, info.Width);
        Assert.Equal(2, info.Height);
    }

    [Fact]
    public void TruncatedIco_FailsWithoutThrowing()
    {
        var payload = BuildDib(2, 2, 32, (x, y) => (10, 20, 30, 255));
        var ico = WrapIcon(payload, 2, 2);

        foreach (var cut in new[] { 6, ico.Length / 2, ico.Length - 1 })
        {
            Assert.False(ImageCodec.TryDecode(ico.AsSpan(0, cut), out _, out _, out var error));
            Assert.NotEqual(DecodeError.None, error);
        }
    }

    [Fact]
    public void ZeroEntryCount_IsNotDetectedAsIco()
    {
        var ico = new byte[22];
        BinaryPrimitives.WriteUInt16LittleEndian(ico, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(ico.AsSpan(2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(ico.AsSpan(4), 0);
        Assert.NotEqual(ImageFormat.Ico, ImageCodec.DetectFormat(ico));
        Assert.False(ImageCodec.TryDecode(ico, out _, out _, out var error));
        Assert.NotEqual(DecodeError.None, error);
    }

    [Fact]
    public void EntryOffsetBeyondEnd_IsTruncated()
    {
        // S-14：偏移声明超出已读数据属长度不足，不是结构非法。
        var ico = WrapIcon(new byte[8], 1, 1);
        BinaryPrimitives.WriteInt32LittleEndian(ico.AsSpan(18), 4096);
        Assert.False(ImageCodec.TryDecode(ico, out _, out _, out var error));
        Assert.Equal(DecodeError.Truncated, error);
    }

    [Theory]
    [InlineData(PixelFormat.Rgb24, 3)]
    [InlineData(PixelFormat.Bgr24, 3)]
    [InlineData(PixelFormat.Gray8, 1)]
    [InlineData(PixelFormat.Bgra32, 4)]
    public void Encode_NonRgbaSourceLayout_RoundTrips(PixelFormat format, int bytesPerPixel)
    {
        // TP03：单帧 ICO 源布局承诺 Rgb24/Bgr24/Gray8 均可编码；
        // 带填充 stride 的 Bgra32 曾用原始 stride 读错源行。
        const int width = 3;
        const int height = 2;
        var paddedStride = width * bytesPerPixel + 2;
        var source = new byte[paddedStride * height];
        Array.Fill(source, (byte)0xEE);
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var offset = y * paddedStride + x * bytesPerPixel;
            if (format == PixelFormat.Gray8)
            {
                source[offset] = (byte)(30 + x + y * width);
            }
            else if (format == PixelFormat.Bgra32)
            {
                source[offset] = (byte)(50 + x);       // B
                source[offset + 1] = (byte)(60 + y);   // G
                source[offset + 2] = (byte)(70 + x);   // R
                source[offset + 3] = 255;
            }
            else if (format == PixelFormat.Bgr24)
            {
                source[offset] = (byte)(80 + x);
                source[offset + 1] = (byte)(90 + y);
                source[offset + 2] = (byte)(100 + x);
            }
            else
            {
                source[offset] = (byte)(110 + x);
                source[offset + 1] = (byte)(120 + y);
                source[offset + 2] = (byte)(130 + x);
            }
        }

        var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Ico);
        var product = new byte[bound];
        Assert.True(ImageCodec.TryEncodeIco(source, width, height, paddedStride, product, out var written, out var error, format), error.ToString());

        Assert.True(ImageCodec.TryDecode(product.AsSpan(0, written), out var decoded, out _, out var decodeError), decodeError.ToString());
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var offset = y * paddedStride + x * bytesPerPixel;
            var expected = format switch
            {
                PixelFormat.Gray8 => new[] { source[offset], source[offset], source[offset], (byte)255 },
                PixelFormat.Bgra32 => new[] { source[offset + 2], source[offset + 1], source[offset], source[offset + 3] },
                PixelFormat.Bgr24 => new[] { source[offset + 2], source[offset + 1], source[offset], (byte)255 },
                _ => new[] { source[offset], source[offset + 1], source[offset + 2], (byte)255 },
            };
            var actualOffset = (y * width + x) * 4;
            Assert.Equal(expected, decoded.AsSpan(actualOffset, 4).ToArray());
        }
    }

    [Fact]
    public void Encode_IsDeterministic()
    {
        var source = BuildRgba(3, 3);
        var bound = ImageCodec.GetMaxEncodedSize(3, 3, ImageFormat.Ico);
        var first = new byte[bound];
        var second = new byte[bound];
        Assert.True(ImageCodec.TryEncodeIco(source, 3, 3, 12, first, out var firstWritten, out var error), error.ToString());
        Assert.True(ImageCodec.TryEncodeIco(source, 3, 3, 12, second, out var secondWritten, out error), error.ToString());
        Assert.Equal(firstWritten, secondWritten);
        Assert.Equal(first.AsSpan(0, firstWritten).ToArray(), second.AsSpan(0, secondWritten).ToArray());
    }

    private static byte[] BuildRgba(int width, int height)
    {
        var rgba = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            rgba[i * 4] = (byte)(i * 7);
            rgba[i * 4 + 1] = (byte)(i * 11);
            rgba[i * 4 + 2] = (byte)(i * 13);
            rgba[i * 4 + 3] = 255;
        }

        return rgba;
    }

    private static byte[] BuildDib(
        int width,
        int height,
        int bitCount,
        Func<int, int, (int R, int G, int B, int A)> pixel,
        bool[]? transparent = null,
        Func<int, int, int>? paletteIndex = null)
    {
        var paletteCount = bitCount <= 8 ? 1 << bitCount : 0;
        var xorStride = (width * bitCount + 31) / 32 * 4;
        var xorSize = xorStride * height;
        var andStride = (width + 31) / 32 * 4;
        var andSize = andStride * height;
        var payload = new byte[40 + paletteCount * 4 + xorSize + andSize];

        BinaryPrimitives.WriteInt32LittleEndian(payload, 40);
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(4), width);
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(8), height * 2);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(12), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(14), (ushort)bitCount);
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(16), 0);
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(20), xorSize);

        for (var i = 0; i < paletteCount; i++)
        {
            var p = 40 + i * 4;
            var level = i == 0 ? (byte)0 : (byte)255;
            payload[p] = level;
            payload[p + 1] = level;
            payload[p + 2] = level;
            payload[p + 3] = 0;
        }

        var xorOffset = 40 + paletteCount * 4;
        for (var y = 0; y < height; y++)
        {
            var row = xorOffset + (height - 1 - y) * xorStride;
            for (var x = 0; x < width; x++)
            {
                var (r, g, b, a) = pixel(x, y);
                switch (bitCount)
                {
                    case 32:
                        payload[row + x * 4] = (byte)b;
                        payload[row + x * 4 + 1] = (byte)g;
                        payload[row + x * 4 + 2] = (byte)r;
                        payload[row + x * 4 + 3] = (byte)a;
                        break;
                    case 24:
                        payload[row + x * 3] = (byte)b;
                        payload[row + x * 3 + 1] = (byte)g;
                        payload[row + x * 3 + 2] = (byte)r;
                        break;
                    case 8:
                        payload[row + x] = (byte)(paletteIndex?.Invoke(x, y) ?? 0);
                        break;
                    case 1:
                        if ((paletteIndex?.Invoke(x, y) ?? 0) != 0)
                        {
                            payload[row + (x >> 3)] |= (byte)(1 << (7 - (x & 7)));
                        }

                        break;
                }
            }
        }

        var andOffset = xorOffset + xorSize;
        for (var y = 0; y < height; y++)
        {
            var row = andOffset + (height - 1 - y) * andStride;
            for (var x = 0; x < width; x++)
            {
                if (transparent is not null && transparent[y * width + x])
                {
                    payload[row + (x >> 3)] |= (byte)(1 << (7 - (x & 7)));
                }
            }
        }

        return payload;
    }

    private static byte[] WrapIcon(byte[] payload, int width, int height)
        => WrapMulti([(payload, width, height)]);

    private static byte[] WrapMulti((byte[] Payload, int Width, int Height)[] entries)
    {
        var headerSize = 6 + entries.Length * 16;
        var total = headerSize + entries.Sum(entry => entry.Payload.Length);
        var data = new byte[total];
        BinaryPrimitives.WriteUInt16LittleEndian(data, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4), (ushort)entries.Length);

        var offset = headerSize;
        for (var i = 0; i < entries.Length; i++)
        {
            var (payload, width, height) = entries[i];
            var o = 6 + i * 16;
            data[o] = width == 256 ? (byte)0 : (byte)width;
            data[o + 1] = height == 256 ? (byte)0 : (byte)height;
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(o + 4), 1);
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(o + 6), 32);
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(o + 8), payload.Length);
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(o + 12), offset);
            payload.CopyTo(data, offset);
            offset += payload.Length;
        }

        return data;
    }
}

[Trait("Category", "Cur")]
[Trait("Category", "cur")]
public class CurTests
{
    [Fact]
    public void Cur_RoundTripsThroughFacade()
    {
        var source = new byte[2 * 1 * 4];
        source[0] = 9;
        source[1] = 8;
        source[2] = 7;
        source[3] = 255;
        source[4] = 6;
        source[5] = 5;
        source[6] = 4;
        source[7] = 255;

        var bound = ImageCodec.GetMaxEncodedSize(2, 1, ImageFormat.Cur);
        var product = new byte[bound];
        var options = new CurEncodeOptions { HotspotX = 1, HotspotY = 0 };
        Assert.True(ImageCodec.TryEncodeCur(source, 2, 1, 8, options, product, out var written, out var error), error.ToString());

        Assert.Equal(ImageFormat.Cur, ImageCodec.DetectFormat(product.AsSpan(0, written)));
        Assert.True(ImageCodec.TryDecode(product.AsSpan(0, written), out var decoded, out var info, out var decodeError), decodeError.ToString());
        Assert.Equal(ImageFormat.Cur, info.Format);
        Assert.Equal(source, decoded);
    }
}

[Trait("Category", "Ani")]
[Trait("Category", "ani")]
public class AniTests
{
    [Fact]
    public void Ani_DecodesFirstEmbeddedIcon()
    {
        var source = new byte[2 * 2 * 4];
        for (var i = 0; i < source.Length; i += 4)
        {
            source[i] = 200;
            source[i + 1] = 100;
            source[i + 2] = 50;
            source[i + 3] = 255;
        }

        var bound = ImageCodec.GetMaxEncodedSize(2, 2, ImageFormat.Ico);
        var ico = new byte[bound];
        Assert.True(ImageCodec.TryEncodeIco(source, 2, 2, 8, ico, out var icoWritten, out var error), error.ToString());

        var ani = BuildAni(ico.AsSpan(0, icoWritten).ToArray());
        Assert.Equal(ImageFormat.Ani, ImageCodec.DetectFormat(ani));
        Assert.True(ImageCodec.TryDecode(ani, out var decoded, out var info, out var decodeError), decodeError.ToString());
        Assert.Equal(ImageFormat.Ani, info.Format);
        Assert.Equal(2, info.Width);
        Assert.Equal(2, info.Height);
        Assert.Equal(source, decoded);
    }

    [Theory]
    [InlineData(257, 256)]
    [InlineData(256, 257)]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    public void GetMaxEncodedSize_IconDimensionBeyondFormatLimit_Throws(int width, int height)
    {
        // A-1：0 只表示「格式无编码方向」。ICO/CUR 的 256 是格式上限，按非法尺寸抛。
        Assert.Throws<ArgumentOutOfRangeException>(() => ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Ico));
        Assert.Throws<ArgumentOutOfRangeException>(() => ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Cur));
    }

    [Fact]
    public void GetMaxEncodedSize_IconAtFormatLimit_ReturnsPositive()
    {
        Assert.True(ImageCodec.GetMaxEncodedSize(256, 256, ImageFormat.Ico) > 0);
        Assert.True(ImageCodec.GetMaxEncodedSize(256, 256, ImageFormat.Cur) > 0);
    }

    [Fact]
    public void GetMaxEncodedSize_FormatWithoutEncoder_ReturnsZero()
    {
        Assert.Equal(0, ImageCodec.GetMaxEncodedSize(1, 1, ImageFormat.Ani));
        Assert.Equal(0, ImageCodec.GetMaxEncodedSize(1, 1, ImageFormat.Unknown));
    }

    private static byte[] BuildAni(byte[] ico)
    {
        var pad = ico.Length & 1;
        var iconChunk = 8 + ico.Length + pad;
        var listPayload = 4 + iconChunk;
        var riffSize = 4 + 8 + listPayload;
        var data = new byte[8 + riffSize];
        "RIFF"u8.CopyTo(data);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), riffSize);
        "ACON"u8.CopyTo(data.AsSpan(8));
        "LIST"u8.CopyTo(data.AsSpan(12));
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(16), listPayload);
        "fram"u8.CopyTo(data.AsSpan(20));
        "icon"u8.CopyTo(data.AsSpan(24));
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(28), ico.Length);
        ico.CopyTo(data, 32);
        return data;
    }
}
