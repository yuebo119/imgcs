#pragma warning disable xUnit1051
using ImgCs.TestKit;
using Sdcb.SimdCodecs;
using Sdcb.SimdCodecs.Abstractions;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Webp")]
[Trait("Category", "webp")]
public class WebpEncodeTests
{
    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(17, 13)]
    [InlineData(64, 64)]
    public void RoundTrip_OursToOurs(int width, int height)
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, width, height, 51);
        var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Webp, null);
        var encoded = new byte[bound];
        Assert.True(ImageCodec.TryEncode(rgba, width, height, width * 4, ImageFormat.Webp, null, encoded, out var written, out var error), error.ToString());

        var decoded = new byte[width * height * 4];
        Assert.True(ImageCodec.TryDecodeInto(encoded.AsSpan(0, written), decoded, width * 4, out _, out var decodeError), decodeError.ToString());
        Assert.Equal(rgba, decoded);
    }

    /// <summary>
    /// palette 路径的「距离 width」匹配曾用原始 width 而非打包域行宽 mainWidth，
    /// 比较的是上 8 行同包位置（bundle=8 时），TextLike 大图往返破坏（首差行 60 列 3）。
    /// 该测试在修复前红；>256 色走预测路径（mainWidth==width）不受影响，故需两色大图锁定。
    /// </summary>
    [Fact]
    public void RoundTrip_TwoColorWide_WidthMatchUsesPackedWidth()
    {
        const int width = 1920;
        const int height = 64;
        var rgba = TestCorpus.Build(TestCorpusProfile.TextLike, width, height, 0xBEEF);
        var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Webp, null);
        var encoded = new byte[bound];
        Assert.True(ImageCodec.TryEncode(rgba, width, height, width * 4, ImageFormat.Webp, null, encoded, out var written, out var error), error.ToString());

        var decoded = new byte[width * height * 4];
        Assert.True(ImageCodec.TryDecodeInto(encoded.AsSpan(0, written), decoded, width * 4, out _, out var decodeError), decodeError.ToString());
        Assert.Equal(rgba, decoded);
    }

    /// <summary>
    /// PhotoLike 大图的哈希链匹配曾产生超过 VP8L 距离码值域上限（1,048,576）的匹配距离：
    /// 编码端 lastCode 分支的额外位被 WriteBits 截断（18 位写不下），解码端读出错误距离、
    /// 拷贝源错位（首差像素 (1304, 587)）。该测试在 2026-11-20 距离上限修复前红。
    /// PhotoLike 的 R 通道周期随机注入使同 4 前缀候选分布很远，是唯一稳定触发远距离的语料。
    /// </summary>
    [Fact]
    public void RoundTrip_PhotoLikeFullFrame_HashDistanceWithinCodeRange()
    {
        const int width = 1920;
        const int height = 1080;
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 0xBEEF);
        var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Webp, null);
        var encoded = new byte[bound];
        Assert.True(ImageCodec.TryEncode(rgba, width, height, width * 4, ImageFormat.Webp, null, encoded, out var written, out var error), error.ToString());

        var decoded = new byte[width * height * 4];
        Assert.True(ImageCodec.TryDecodeInto(encoded.AsSpan(0, written), decoded, width * 4, out _, out var decodeError), decodeError.ToString());
        Assert.Equal(rgba, decoded);
    }

    [Fact]
    public void RoundTrip_TwoColors_PerChannelSimpleCodes()
    {
        const int width = 8;
        const int height = 8;
        var rgba = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            var even = (i & 1) == 0;
            rgba[i * 4] = even ? (byte)10 : (byte)200;
            rgba[i * 4 + 1] = even ? (byte)20 : (byte)150;
            rgba[i * 4 + 2] = even ? (byte)30 : (byte)100;
            rgba[i * 4 + 3] = 255;
        }

        var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Webp, null);
        var encoded = new byte[bound];
        ImgCs.Codecs.Webp.Vp8lEncoder.Log = [];
        Assert.True(ImageCodec.TryEncode(rgba, width, height, width * 4, ImageFormat.Webp, null, encoded, out var written, out var error), error.ToString());
        var encLog = ImgCs.Codecs.Webp.Vp8lEncoder.Log.ToArray();
        ImgCs.Codecs.Webp.Vp8lEncoder.Log = null;

        var decoded = new byte[width * height * 4];
        ImgCs.Codecs.Webp.Vp8lDecoder.Trace = true;
        ImgCs.Codecs.Webp.Vp8lDecoder.Log.Clear();
        Assert.True(ImageCodec.TryDecodeInto(encoded.AsSpan(0, written), decoded, width * 4, out _, out var decodeError), decodeError.ToString());
        ImgCs.Codecs.Webp.Vp8lDecoder.Trace = false;
        var firstDiff = -1;
        for (var i = 0; i < rgba.Length; i++) if (rgba[i] != decoded[i]) { firstDiff = i; break; }
        var payloadHex = Convert.ToHexString(encoded.AsSpan(20, written - 20));
        Assert.True(firstDiff < 0, $"hex={payloadHex} firstDiff={firstDiff} exp={rgba[Math.Max(0, firstDiff)]} act={decoded[Math.Max(0, firstDiff)]} enc={string.Join(" ;; ", encLog.Take(12))} dec={string.Join(" ;; ", ImgCs.Codecs.Webp.Vp8lDecoder.Log.Take(25))}");
    }

    [Theory]
    [InlineData(2, 2)]
    [InlineData(17, 13)]
    public void EncodedWebp_IsReadableByReferenceDecoder(int width, int height)
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, width, height, 52);
        var bound = ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Webp, null);
        var encoded = new byte[bound];
        Assert.True(ImageCodec.TryEncode(rgba, width, height, width * 4, ImageFormat.Webp, null, encoded, out var written, out var error), error.ToString());

        using var sdcb = ImageCodecs.Decode(encoded.AsSpan(0, written).ToArray(), PixelFormat.Rgba32);
        var pixels = sdcb.Pixels.ToArray();
        Assert.Equal(rgba, pixels);
    }
}
