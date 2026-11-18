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
