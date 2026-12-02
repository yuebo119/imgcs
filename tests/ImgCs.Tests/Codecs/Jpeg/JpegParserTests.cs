using ImgCs.Codecs.Jpeg;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Jpeg")]
[Trait("Category", "jpeg")]
public class JpegParserTests
{
    [Fact]
    public void ParsesBaselineFrameAndScan()
    {
        var jpeg = JpegFixtures.Encode(32, 32);

        Assert.True(JpegParser.TryParse(jpeg, out var file, out var error), error.ToString());

        Assert.False(file.Frame.Progressive);
        Assert.Equal(32, file.Frame.Width);
        Assert.Equal(32, file.Frame.Height);
        Assert.Equal(3, file.Frame.ComponentCount);
        Assert.Single(file.Scans);
        Assert.True(file.SawEndOfImage);
        Assert.True(file.QuantTables[0].Defined);
        Assert.NotNull(file.DcTables[0]);
        Assert.NotNull(file.AcTables[0]);
    }

    [Fact]
    public void ParsesProgressiveMultiScan()
    {
        var jpeg = JpegFixtures.Encode(32, 32, progressive: true);

        Assert.True(JpegParser.TryParse(jpeg, out var file, out var error), error.ToString());

        Assert.True(file.Frame.Progressive);
        Assert.True(file.Scans.Count >= 2, $"扫描数 {file.Scans.Count}");
        Assert.All(file.Scans, scan => Assert.True(scan.EntropyEnd > scan.EntropyStart));
    }

    [Fact]
    public void ParsesRestartInterval()
    {
        var jpeg = JpegFixtures.Encode(64, 64, restartInterval: 2);

        Assert.True(JpegParser.TryParse(jpeg, out var file, out var error), error.ToString());
        Assert.True(file.RestartInterval > 0);
    }

    [Fact]
    public void ParsesFourFourFourSubsampling()
    {
        var jpeg = JpegFixtures.Encode(32, 32, subsampling: Sdcb.SimdCodecs.Jpeg.JpegSubsampling.Chroma444);

        Assert.True(JpegParser.TryParse(jpeg, out var file, out var error), error.ToString());
        Assert.All(file.Frame.Components, component =>
        {
            Assert.Equal(1, component.HorizontalSampling);
            Assert.Equal(1, component.VerticalSampling);
        });
    }

    [Theory]
    [InlineData(0.1)]
    [InlineData(0.5)]
    [InlineData(0.9)]
    public void TruncatedInput_ReturnsFalse(double fraction)
    {
        var jpeg = JpegFixtures.Encode(32, 32);
        var cut = (int)(jpeg.Length * fraction);

        Assert.False(JpegParser.TryParse(jpeg.AsSpan(0, cut), out _, out var error));
        Assert.NotEqual(DecodeError.None, error);
    }

    [Fact]
    public void ArithmeticCodingMarker_ReturnsUnsupported()
    {
        var jpeg = JpegFixtures.Encode(16, 16);

        // 把 SOF0/SOF2 标记改成 SOF9（算术编码帧）。
        var sofOffset = FindMarker(jpeg, 0xC0, 0xC1, 0xC2);
        Assert.True(sofOffset > 0, "找不到 SOF 标记");
        jpeg[sofOffset + 1] = 0xC9;

        Assert.False(JpegParser.TryParse(jpeg, out _, out var error));
        Assert.Equal(DecodeError.UnsupportedFeature, error);
    }

    [Fact]
    public void TwelveBitPrecision_ReturnsUnsupported()
    {
        var jpeg = JpegFixtures.Encode(16, 16);
        var sofOffset = FindMarker(jpeg, 0xC0, 0xC1, 0xC2);
        Assert.True(sofOffset > 0);

        // SOF 段：标记 2 字节 + 长度 2 字节 + 精度 1 字节
        jpeg[sofOffset + 4] = 12;

        Assert.False(JpegParser.TryParse(jpeg, out _, out var error));
        Assert.Equal(DecodeError.UnsupportedFeature, error);
    }

    [Fact]
    public void FourComponents_ReturnsUnsupported()
    {
        // 手工构造最小 SOF0（4 分量），解析到帧头即拒绝。
        byte[] header =
        [
            0xFF, 0xD8,             // SOI
            0xFF, 0xC0, 0x00, 0x14, // SOF0, 长度 20
            0x08, 0x00, 0x10, 0x00, 0x10, 0x04, // 精度 8, 高 16, 宽 16, 4 分量
            0x01, 0x11, 0x00,
            0x02, 0x11, 0x00,
            0x03, 0x11, 0x00,
            0x04, 0x11, 0x00,
        ];

        Assert.False(JpegParser.TryParse(header, out _, out var error));
        Assert.Equal(DecodeError.UnsupportedFeature, error);
    }

    [Fact]
    public void BadSignature_ReturnsInvalidSignature()
    {
        Assert.False(JpegParser.TryParse([0x00, 0x00, 0x00], out _, out var error));
        Assert.Equal(DecodeError.InvalidSignature, error);
    }

    [Fact]
    public void EmptyInput_ReturnsInvalidSignature()
    {
        Assert.False(JpegParser.TryParse([], out _, out var error));
        Assert.Equal(DecodeError.InvalidSignature, error);
    }

    [Fact]
    public void OversizeDimensions_ReturnsDimensionTooLarge()
    {
        byte[] header =
        [
            0xFF, 0xD8,
            0xFF, 0xC0, 0x00, 0x0B,
            0x08, 0xFF, 0xFF, 0xFF, 0xFF, 0x01, // 精度 8, 65535×65535, 1 分量
            0x01, 0x11, 0x00,
        ];

        Assert.False(JpegParser.TryParse(header, out _, out var error));
        Assert.Equal(DecodeError.DimensionTooLarge, error);
    }

    private static int FindMarker(byte[] data, byte first, byte second, byte third)
    {
        for (var i = 0; i + 1 < data.Length; i++)
        {
            if (data[i] != 0xFF) continue;
            if (data[i + 1] == first || data[i + 1] == second || data[i + 1] == third) return i;
        }

        return -1;
    }
}
