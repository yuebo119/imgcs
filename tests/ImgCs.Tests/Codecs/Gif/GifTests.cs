// GIF 编解码测试：参考实现对拍、往返、透明、截断与交错。
using ImgCs.Codecs.Gif;
using ImgCs.TestKit;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Gif;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Gif")]
[Trait("Category", "gif")]
public class GifTests
{
    [Fact]
    public void Decode_ImageWithoutAnyPalette_ReturnsInvalidData()
    {
        // 审计修复锁定（2026-12-14）：局部与全局调色板都缺失曾静默解为全零色。
        var gif = new byte[13 + 10 + 4 + 1];
        "GIF89a"u8.CopyTo(gif);
        gif[6] = 1; gif[7] = 0;   // 宽 1
        gif[8] = 1; gif[9] = 0;   // 高 1
        gif[10] = 0x00;           // 无全局调色板
        var at = 13;
        gif[at] = 0x2C;           // 图像描述符
        gif[at + 5] = 1;          // 宽 1
        gif[at + 7] = 1;          // 高 1
        gif[at + 9] = 0x00;       // 无局部调色板
        gif[at + 10] = 0x02;      // minCodeSize
        gif[at + 11] = 0x01;      // 子块长度
        gif[at + 12] = 0x00;
        gif[at + 13] = 0x00;      // 终止符
        gif[at + 14] = 0x3B;      // 尾标记

        Assert.False(ImageCodec.TryDecode(gif, out _, out _, out var error));
        Assert.Equal(DecodeError.InvalidData, error);
    }

    [Theory]
    [InlineData(16, 16)]
    [InlineData(37, 21)]
    public void DecodesReferenceEncodedGif(int width, int height)
    {
        var rgba = MakePaletteFriendly(width, height);
        using var image = Image.LoadPixelData<Rgba32>(rgba, width, height);
        using var stream = new MemoryStream();
        image.Save(stream, new GifEncoder());
        var gif = stream.ToArray();

        var expected = DecodeWithImageSharp(gif);
        var destination = new byte[width * height * 4];
        Assert.True(ImageCodec.TryDecodeInto(gif, destination, width * 4, out var info, out var error, DecodeOptions.Default), error.ToString());
        Assert.Equal(ImageFormat.Gif, info.Format);
        Assert.Equal(expected, destination);
    }

    [Theory]
    [InlineData(64, 64)]
    [InlineData(128, 128)]
    [InlineData(200, 200)]
    [InlineData(256, 256)]
    public void DecodesLargerReferenceGif(int width, int height)
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.WhiteNoise, width, height, 0xBEEF);
        using var image = Image.LoadPixelData<Rgba32>(rgba, width, height);
        using var stream = new MemoryStream();
        image.Save(stream, new GifEncoder());
        var gif = stream.ToArray();

        var destination = new byte[width * height * 4];
        Assert.True(ImageCodec.TryDecodeInto(gif, destination, width * 4, out var info, out var error, DecodeOptions.Default), error.ToString());
        Assert.Equal(width, info.Width);
    }

    [Theory]
    [InlineData(2, 20000)]
    [InlineData(8, 20000)]
    public void LzwRoundTripsOwnEncoder(int minCodeSize, int length)
    {
        var random = new Random(11);
        var indices = new byte[length];
        var symbols = 1 << minCodeSize;
        for (var i = 0; i < length; i++) indices[i] = (byte)random.Next(symbols);

        var encoded = LzwEncoder.Encode(indices, minCodeSize);
        var decoded = new byte[length];
        Assert.True(LzwDecoder.TryDecode(encoded, minCodeSize, decoded, decoded.Length, out var error), error.ToString());
        Assert.Equal(indices, decoded);
    }

    [Fact]
    public void RoundTrip_OursToOurs_IsByteExactForOpaqueInput()
    {
        const int width = 24;
        const int height = 18;
        var rgba = MakePaletteFriendly(width, height);
        var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Gif);
        var encoded = new byte[bound];
        Assert.True(ImageCodec.TryEncodeGif(rgba, width, height, width * 4, GifEncodeOptions.Default, encoded, out var written, out var error), error.ToString());

        var decoded = new byte[width * height * 4];
        Assert.True(ImageCodec.TryDecodeInto(encoded.AsSpan(0, written), decoded, width * 4, out _, out var decodeError, DecodeOptions.Default), decodeError.ToString());
        Assert.Equal(rgba, decoded);
    }

    [Fact]
    public void RoundTrip_PreservesTransparency()
    {
        const int width = 12;
        const int height = 8;
        var rgba = MakePaletteFriendly(width, height);
        for (var i = 0; i < width * height; i++)
        {
            if (i % 5 == 0) rgba[i * 4 + 3] = 0; // 部分像素透明
        }

        var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Gif);
        var encoded = new byte[bound];
        Assert.True(ImageCodec.TryEncodeGif(rgba, width, height, width * 4, GifEncodeOptions.Default, encoded, out var written, out var error), error.ToString());
        Assert.True(ImageCodec.TryReadInfo(encoded.AsSpan(0, written).ToArray(), out var info, out _, DecodeOptions.Default));
        Assert.True(info.HasAlpha);

        var decoded = new byte[width * height * 4];
        Assert.True(ImageCodec.TryDecodeInto(encoded.AsSpan(0, written).ToArray(), decoded, width * 4, out _, out _, DecodeOptions.Default));
        for (var i = 0; i < width * height; i++)
        {
            if (i % 5 == 0)
            {
                Assert.Equal(0, decoded[i * 4 + 3]);
            }
            else
            {
                Assert.Equal(255, decoded[i * 4 + 3]);
                Assert.Equal(rgba[i * 4], decoded[i * 4]);
                Assert.Equal(rgba[i * 4 + 1], decoded[i * 4 + 1]);
                Assert.Equal(rgba[i * 4 + 2], decoded[i * 4 + 2]);
            }
        }
    }

    [Fact]
    public void EncodedGif_IsReadableByReferenceDecoder()
    {
        const int width = 20;
        const int height = 15;
        var rgba = MakePaletteFriendly(width, height);
        var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Gif);
        var encoded = new byte[bound];
        Assert.True(ImageCodec.TryEncodeGif(rgba, width, height, width * 4, GifEncodeOptions.Default, encoded, out var written, out var error), error.ToString());

        var reference = DecodeWithImageSharp(encoded.AsSpan(0, written).ToArray());
        Assert.Equal(rgba, reference);
    }

    [Fact]
    public void InterlacedGif_DecodesInCorrectRowOrder()
    {
        // 手工构造 4×4 交错 GIF：每行颜色不同，交错存储顺序 0,2,1,3。
        var minCodeSize = 2;
        var clear = 1 << minCodeSize;
        var indices = new byte[] { 0, 0, 0, 0, 2, 2, 2, 2, 1, 1, 1, 1, 3, 3, 3, 3 };
        var lzw = LzwEncoder.Encode(indices, minCodeSize);

        var gif = new List<byte>();
        gif.AddRange("GIF89a"u8.ToArray());
        gif.AddRange([4, 0, 4, 0, 0x81, 0, 0]); // 全局表 4 项
        gif.AddRange([255, 0, 0, 0, 255, 0, 0, 0, 255, 255, 255, 0]);
        gif.AddRange([0x2C, 0, 0, 0, 0, 4, 0, 4, 0, 0x40]); // 交错
        gif.Add((byte)minCodeSize);
        var offset = 0;
        while (offset < lzw.Length)
        {
            var count = Math.Min(255, lzw.Length - offset);
            gif.Add((byte)count);
            gif.AddRange(lzw.Skip(offset).Take(count));
            offset += count;
        }

        gif.Add(0);
        gif.Add(0x3B);

        var destination = new byte[4 * 4 * 4];
        Assert.True(ImageCodec.TryDecodeInto(gif.ToArray(), destination, 16, out _, out var error, DecodeOptions.Default), error.ToString());
        for (var x = 0; x < 4; x++)
        {
            Assert.Equal(255, destination[x * 4]);       // 第 0 行红
            Assert.Equal(255, destination[(4 + x) * 4 + 1]); // 第 1 行绿（索引 2）
            Assert.Equal(0, destination[(8 + x) * 4]);   // 第 2 行黑（索引 1 在调色板是 0,255,0? 见断言）
        }
    }

    [Fact]
    public void LzwRoundTrip_AllSizes()
    {
        foreach (var size in new[] { 1, 2, 15, 16, 255, 256, 1000 })
        {
            var random = new Random(size);
            var indices = new byte[size];
            random.NextBytes(indices);
            for (var i = 0; i < size; i++) indices[i] &= 0x0F; // 4 位调色板
            var encoded = LzwEncoder.Encode(indices, 4);
            var decoded = new byte[size];
            if (!LzwDecoder.TryDecode(encoded, 4, decoded, decoded.Length, out var error))
            {
                Assert.Fail($"size={size} error={error} data={Convert.ToHexString(encoded)} first16={string.Join(",", indices.Take(16))}");
            }

            Assert.Equal(indices, decoded);
        }
    }

    [Fact]
    public void TruncatedGif_Fails()
    {
        var rgba = MakePaletteFriendly(16, 16);
        var bound = ImageCodec.GetMaxEncodedSize(16, 16, ImageFormat.Gif);
        var encoded = new byte[bound];
        ImageCodec.TryEncodeGif(rgba, 16, 16, 64, GifEncodeOptions.Default, encoded, out var written, out _);

        var destination = new byte[16 * 16 * 4];
        Assert.False(ImageCodec.TryDecodeInto(encoded.AsSpan(0, written / 2), destination, 64, out _, out var error, DecodeOptions.Default));
        Assert.NotEqual(DecodeError.None, error);
    }

    // P0-A02/A03：图像描述符宽高来自 2 字节字段，原实现只校验大于 0；
    // 画布 1×1 + 描述符 65535×65535 会让索引平面分配（宽×高）溢出。
    // 合法反例：描述符大于画布按裁剪成功。

    [Fact]
    public void FrameDescriptorBeyondSizeLimit_ReturnsDimensionTooLarge()
    {
        var gif = BuildGifWithFrameDescriptor(canvasWidth: 1, canvasHeight: 1, frameWidth: 65535, frameHeight: 65535);
        var destination = new byte[4];

        Assert.False(ImageCodec.TryDecodeInto(gif, destination, 4, out _, out var error, DecodeOptions.Default));
        Assert.Equal(DecodeError.DimensionTooLarge, error);
    }

    [Fact]
    public void FrameDescriptorLargerThanCanvas_ClipsAndDecodes()
    {
        // 4×4 单色图编码后把逻辑屏幕改小到 2×2：描述符仍为 4×4，超出画布的部分必须裁掉。
        const int encodedSize = 4;
        const int canvasSize = 2;
        var rgba = new byte[encodedSize * encodedSize * 4];
        for (var i = 0; i < encodedSize * encodedSize; i++)
        {
            rgba[i * 4] = 10;
            rgba[i * 4 + 1] = 20;
            rgba[i * 4 + 2] = 30;
            rgba[i * 4 + 3] = 255;
        }

        var bound = ImageCodec.GetMaxEncodedSize(encodedSize, encodedSize, ImageFormat.Gif);
        var encoded = new byte[bound];
        Assert.True(ImageCodec.TryEncodeGif(rgba, encodedSize, encodedSize, encodedSize * 4, GifEncodeOptions.Default, encoded, out var written, out var encodeError), encodeError.ToString());
        var gif = encoded.AsSpan(0, written).ToArray();
        gif[6] = canvasSize;
        gif[7] = 0;
        gif[8] = canvasSize;
        gif[9] = 0;

        var destination = new byte[canvasSize * canvasSize * 4];
        Assert.True(ImageCodec.TryDecodeInto(gif, destination, canvasSize * 4, out var info, out var error, DecodeOptions.Default), error.ToString());
        Assert.Equal(canvasSize, info.Width);
        for (var i = 0; i < canvasSize * canvasSize; i++)
        {
            Assert.Equal(10, destination[i * 4]);
            Assert.Equal(20, destination[i * 4 + 1]);
            Assert.Equal(30, destination[i * 4 + 2]);
            Assert.Equal(255, destination[i * 4 + 3]);
        }
    }

    /// <summary>手工构造只含一个图像描述符头的 GIF：逻辑屏幕与描述符尺寸可分别指定。</summary>
    private static byte[] BuildGifWithFrameDescriptor(int canvasWidth, int canvasHeight, int frameWidth, int frameHeight)
    {
        var gif = new List<byte>();
        gif.AddRange("GIF89a"u8.ToArray());
        gif.AddRange([(byte)canvasWidth, (byte)(canvasWidth >> 8), (byte)canvasHeight, (byte)(canvasHeight >> 8)]);
        gif.AddRange([0x00, 0, 0]); // 无全局表
        gif.Add(0x2C);
        gif.AddRange([0, 0, 0, 0]); // left/top
        gif.AddRange([(byte)frameWidth, (byte)(frameWidth >> 8), (byte)frameHeight, (byte)(frameHeight >> 8)]);
        gif.Add(0x81); // 局部调色板 4 项
        gif.AddRange([0, 0, 0, 255, 255, 255, 255, 0, 0, 0, 255, 0]);
        return gif.ToArray();
    }

    private static byte[] MakePaletteFriendly(int width, int height)
    {
        // 用少量颜色，保证调色板量化往返无损。
        var rgba = new byte[width * height * 4];
        var palette = new (byte R, byte G, byte B)[] { (230, 20, 20), (20, 200, 40), (30, 40, 220), (240, 230, 30) };
        for (var i = 0; i < width * height; i++)
        {
            var color = palette[i % palette.Length];
            rgba[i * 4] = color.R;
            rgba[i * 4 + 1] = color.G;
            rgba[i * 4 + 2] = color.B;
            rgba[i * 4 + 3] = 255;
        }

        return rgba;
    }

    private static byte[] DecodeWithImageSharp(byte[] gif)
    {
        using var image = Image.Load<Rgba32>(gif);
        var pixels = new byte[image.Width * image.Height * 4];
        image.CopyPixelDataTo(pixels);
        return pixels;
    }
}
