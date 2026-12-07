using System.Buffers.Binary;
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

/// <summary>
/// PNG 编码契约（FR-08）与 16 位降位舍入（FR-09）：Auto 色彩类型、tRNS 条件、
/// 16 位 → 8 位的四舍五入归一化。
/// </summary>
[Trait("Category", "Png")]
[Trait("Category", "png")]
public class PngColorContractTests
{
    [Fact]
    public void AutoOpaquePalette_DoesNotWriteTransparencyChunk()
    {
        const int width = 8;
        const int height = 8;
        var rgba = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            var white = (i & 1) == 0;
            rgba[i * 4] = (byte)(white ? 255 : 0);
            rgba[i * 4 + 1] = (byte)(white ? 255 : 0);
            rgba[i * 4 + 2] = (byte)(white ? 255 : 0);
            rgba[i * 4 + 3] = 255;
        }

        var encoded = Encode(rgba, width, height);
        Assert.Equal(3, encoded[25]); // Auto：两色不透明 → 调色板（1 位）
        Assert.Equal(-1, FindChunk(encoded, "tRNS"u8));
    }

    [Fact]
    public void AutoTransparentPalette_WritesTrnsWithCorrectIndex()
    {
        const int width = 8;
        const int height = 8;
        var rgba = new byte[width * height * 4];
        // 首像素透明色先出现 → 索引 0；其余为同一颜色的不透明版本 → 索引 1。
        for (var i = 0; i < width * height; i++)
        {
            rgba[i * 4] = 10;
            rgba[i * 4 + 1] = 20;
            rgba[i * 4 + 2] = 30;
            rgba[i * 4 + 3] = i == 0 ? (byte)0 : (byte)255;
        }

        var encoded = Encode(rgba, width, height);
        Assert.Equal(3, encoded[25]); // Auto：含 alpha 的两色 → 调色板 + tRNS

        var trns = FindChunk(encoded, "tRNS"u8);
        Assert.True(trns >= 0, "含透明像素的 Auto 调色板必须写 tRNS");
        var length = (int)BinaryPrimitives.ReadUInt32BigEndian(encoded.AsSpan(trns - 8));
        Assert.Equal(2, length); // 两个调色板项的全长数组
        Assert.Equal(0, encoded[trns]);
        Assert.Equal(255, encoded[trns + 1]);

        Assert.True(ImageCodec.TryDecode(encoded, out var decoded, out _, out var error), error.ToString());
        Assert.Equal(0, decoded[3]);
        Assert.All(Enumerable.Range(1, width * height - 1), pixel => Assert.Equal(255, decoded[pixel * 4 + 3]));
    }

    [Fact]
    public void SixteenBitGray_DownconvertsWithRoundToNearest()
    {
        // FR-D-08 / FR-09：(v * 255 + 32767) / 65535。
        ushort[] values = [0, 128, 255, 32767, 32768, 65535];
        var png = PngTestWriter.Build16BitGray(values.Length, 1, values);

        Assert.True(ImageCodec.TryDecode(png, out var rgba, out var info, out var error), error.ToString());
        Assert.Equal(16, info.BitsPerChannel);
        Assert.Equal(6 * 4, rgba.Length);

        byte[] expected = [0, 0, 1, 127, 128, 255];
        for (var i = 0; i < values.Length; i++)
        {
            Assert.Equal(expected[i], rgba[i * 4]);
            Assert.Equal(expected[i], rgba[i * 4 + 1]);
            Assert.Equal(expected[i], rgba[i * 4 + 2]);
            Assert.Equal(255, rgba[i * 4 + 3]);
        }
    }

    private static byte[] Encode(byte[] rgba, int width, int height)
    {
        var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Png);
        var encoded = new byte[bound];
        Assert.True(
            ImageCodec.TryEncodePng(rgba, width, height, width * 4, PngEncodeOptions.Default, encoded, out var written, out var error),
            error.ToString());
        return encoded.AsSpan(0, written).ToArray();
    }

    /// <summary>返回 chunk 载荷起始偏移；找不到返回 -1。</summary>
    private static int FindChunk(byte[] png, ReadOnlySpan<byte> type)
    {
        var position = 8;
        while (position + 12 <= png.Length)
        {
            var length = (int)BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(position));
            if (position + 12 + length > png.Length) return -1;
            if (png.AsSpan(position + 4, 4).SequenceEqual(type)) return position + 8;
            position += 12 + length;
        }

        return -1;
    }
}
