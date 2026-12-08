// IR-18（ADR-035）：WebP 无损 effort 三档。体积随 effort 不增，像素逐字节不变。
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Webp")]
public class WebpEffortTests
{
    private const int Width = 64;
    private const int Height = 64;

    [Fact]
    public void EffortOrder_SizeNonIncreasing()
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, Width, Height, 17);
        var fast = Encode(rgba, WebpLosslessEffort.Fast, out var fastWritten);
        var normal = Encode(rgba, WebpLosslessEffort.Default, out var normalWritten);
        var high = Encode(rgba, WebpLosslessEffort.High, out var highWritten);

        Assert.True(normalWritten <= fastWritten, $"Default {normalWritten} B 应不大于 Fast {fastWritten} B");
        Assert.True(highWritten <= normalWritten, $"High {highWritten} B 应不大于 Default {normalWritten} B");
        Assert.True(fast.Length > 0 && normal.Length > 0 && high.Length > 0);
    }

    [Fact]
    public void AllEfforts_DecodeToSamePixels()
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, Width, Height, 17);
        byte[]? reference = null;
        foreach (var effort in new[] { WebpLosslessEffort.Fast, WebpLosslessEffort.Default, WebpLosslessEffort.High })
        {
            var encoded = Encode(rgba, effort, out var written);
            Assert.True(ImageCodec.TryDecode(encoded.AsSpan(0, written), out var pixels, out var info, out var error), $"{effort}: {error}");
            Assert.Equal(Width, info.Width);
            Assert.Equal(Height, info.Height);
            if (reference is null)
            {
                reference = pixels;
            }
            else
            {
                Assert.True(reference.AsSpan().SequenceEqual(pixels), $"{effort} 的解码像素与 Fast 不一致");
            }
        }
    }

    [Fact]
    public void DefaultEffort_MatchesLegacyEntryPoint()
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, Width, Height, 17);
        var legacy = new byte[ImageCodec.GetMaxEncodedSize(Width, Height, ImageFormat.Webp)];
        Assert.True(ImageCodec.TryEncodeWebp(rgba, Width, Height, Width * 4, legacy, out var legacyWritten, out var legacyError), legacyError.ToString());

        var explicitDefault = Encode(rgba, WebpLosslessEffort.Default, out var defaultWritten);
        Assert.Equal(legacyWritten, defaultWritten);
        Assert.True(legacy.AsSpan(0, legacyWritten).SequenceEqual(explicitDefault.AsSpan(0, defaultWritten)));
    }

    private static byte[] Encode(byte[] rgba, WebpLosslessEffort effort, out int written)
    {
        var webp = new byte[ImageCodec.GetMaxEncodedSize(Width, Height, ImageFormat.Webp)];
        var options = new WebpLosslessEncodeOptions { Effort = effort };
        Assert.True(ImageCodec.TryEncodeWebpLossless(rgba, Width, Height, Width * 4, options, webp, out written, out var error), $"{effort}: {error}");
        return webp;
    }
}
