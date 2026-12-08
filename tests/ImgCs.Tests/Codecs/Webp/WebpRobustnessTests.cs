using ImgCs.Codecs.Webp;
using ImgCs.Codecs.Webp.Vp8;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Webp")]
public class WebpRobustnessTests
{
    [Fact]
    public void TryDecode_OverPixelLimit_DecidedAtFacadeNotInsideDecoder()
    {
        // ADR-035（IR-15）：像素上限判定移到门面（DecodeOptions.IsValid），内部解码器只守
        // 五亿的绝对上限。VP8 尺寸字段最大 16383×16383（268 MP）：默认一亿拒绝，放宽后可解。
        var payload = new byte[10];
        payload[3] = 0x9D;
        payload[4] = 0x01;
        payload[5] = 0x2A;
        payload[6] = 0xFF;
        payload[7] = 0x3F;
        payload[8] = 0xFF;
        payload[9] = 0x3F;

        var ok = Vp8Decoder.TryDecode(payload, new byte[1], 4, out _, out _, out var error);

        Assert.False(ok); // 载荷本身不完整
        Assert.NotEqual(DecodeError.DimensionTooLarge, error);
        Assert.False(DecodeOptions.Default.IsValid(16383, 16383));
        Assert.True(new DecodeOptions { AllowAboveDefaultPixels = true }.IsValid(16383, 16383));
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
