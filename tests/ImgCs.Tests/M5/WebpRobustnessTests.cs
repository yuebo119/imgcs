using ImgCs.Codecs.Webp;
using ImgCs.Codecs.Webp.Vp8;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Webp")]
public class WebpRobustnessTests
{
    [Fact]
    public void TryDecode_OverPixelLimit_ReturnsDimensionTooLargeBeforeAllocation()
    {
        var payload = new byte[10];
        payload[3] = 0x9D;
        payload[4] = 0x01;
        payload[5] = 0x2A;
        payload[6] = 0xFF;
        payload[7] = 0x3F;
        payload[8] = 0xFF;
        payload[9] = 0x3F;

        var ok = Vp8Decoder.TryDecode(payload, new byte[1], 4, out _, out _, out var error);

        Assert.False(ok);
        Assert.Equal(DecodeError.DimensionTooLarge, error);
    }

    [Fact]
    public void TryParse_OverflowingChunkLength_ReturnsTruncated()
    {
        var data = new byte[20];
        "RIFF"u8.CopyTo(data);
        "WEBP"u8.CopyTo(data.AsSpan(8));
        "VP8 "u8.CopyTo(data.AsSpan(12));
        data[16] = 0xFF;
        data[17] = 0xFF;
        data[18] = 0xFF;
        data[19] = 0x7F;

        var ok = WebpContainer.TryParse(data, out _, out var error);

        Assert.False(ok);
        Assert.Equal(DecodeError.Truncated, error);
    }
}
