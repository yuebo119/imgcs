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
        Assert.Equal(DecodeError.UnsupportedArithmeticCoding, error);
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
        Assert.Equal(DecodeError.UnsupportedBitDepth12, error);
    }

    [Fact]
    public void FourComponents_HeaderIsAccepted_ThenTruncated()
    {
        // 手工构造最小 SOF0（4 分量）。4 分量自 ADR-033 起合法（CMYK/YCCK），
        // 本样本没有扫描与 EOI，因此解析应在数据结束后报 Truncated，而不是 UnsupportedFeature。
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
        Assert.Equal(DecodeError.Truncated, error);
    }

    [Fact]
    public void FiveComponents_ReturnsInvalidData()
    {
        byte[] header =
        [
            0xFF, 0xD8,
            0xFF, 0xC0, 0x00, 0x17,
            0x08, 0x00, 0x10, 0x00, 0x10, 0x05,
            0x01, 0x11, 0x00,
            0x02, 0x11, 0x00,
            0x03, 0x11, 0x00,
            0x04, 0x11, 0x00,
            0x05, 0x11, 0x00,
        ];

        Assert.False(JpegParser.TryParse(header, out _, out var error));
        Assert.Equal(DecodeError.InvalidData, error);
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

    [Fact]
    public void SosWithEmptyEntropy_FailsWithoutHanging()
    {
        // P0-A17 审计样本：在完整 JPEG 的熵段起点插入一个空熵段的 SOS。
        // 当前解析器快速返回 InvalidData（position 由 entropyEnd 推进）；若将来该处退回同一位置，
        // 本用例会挂起或超时，锁定「空熵段必须推进或失败」。
        var jpeg = JpegFixtures.Encode(8, 8);
        var sos = -1;
        for (var i = 0; i + 1 < jpeg.Length; i++)
        {
            if (jpeg[i] == 0xFF && jpeg[i + 1] == 0xDA) { sos = i; break; }
        }

        Assert.True(sos > 0, "样本里没有 SOS");
        var segmentLength = (jpeg[sos + 2] << 8) | jpeg[sos + 3];
        var entropyStart = sos + 2 + segmentLength;
        var extra = new byte[] { 0xFF, 0xDA, 0x00, 0x08, 0x01, 0x01, 0x00, 0x00, 0x3F, 0x00 };
        var mutated = jpeg.AsSpan(0, entropyStart).ToArray()
            .Concat(extra)
            .Concat(jpeg.AsSpan(entropyStart).ToArray())
            .ToArray();

        var destination = new byte[8 * 8 * 4];
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        Assert.False(ImageCodec.TryDecodeInto(mutated, destination, 8 * 4, out _, out var error, DecodeOptions.Default));
        Assert.NotEqual(DecodeError.None, error);
        Assert.True(stopwatch.ElapsedMilliseconds < 5000, $"空熵段样本未在有限步内失败（{stopwatch.ElapsedMilliseconds} ms）");
    }

    [Fact]
    public void FourTimesHorizontalSampling_ReturnsUnsupported()
    {
        // P0-C03：上采样实现只支持 1×/2×，4 倍采样必须显式拒绝而不是按 2 倍处理造成越界。
        var jpeg = JpegFixtures.Encode(16, 16, subsampling: Sdcb.SimdCodecs.Jpeg.JpegSubsampling.Chroma444);
        var sof = FindMarker(jpeg, 0xC0, 0xC1, 0xC2);
        Assert.True(sof > 0, "找不到 SOF 标记");
        jpeg[sof + 11] = 0x41; // Y 分量：H=4, V=1

        Assert.False(JpegParser.TryParse(jpeg, out _, out var error));
        Assert.Equal(DecodeError.UnsupportedFeature, error);
    }

    [Fact]
    public void FourComponentInvalidTransform_ReturnsUnsupportedComponentCount()
    {
        // 4 分量只接受 transform 0（CMYK）与 2（YCCK）；改成 1 属不支持的组合（ADR-035 IR-19）。
        var jpeg = JpegFixtures.EncodeWithColor(16, 16, SixLabors.ImageSharp.Formats.Jpeg.JpegEncodingColor.Cmyk);
        var adobe = FindAscii(jpeg, "Adobe");
        Assert.True(adobe > 4, "找不到 APP14 Adobe 标识");
        Assert.True(jpeg[adobe - 4] == 0xFF && jpeg[adobe - 3] == 0xEE, $"Adobe 标识不在 APP14 段内（偏移 {adobe}）");
        jpeg[adobe + 11] = 1; // 版本 2 + flags0 2 + flags1 2 之后的 transform 字节

        // Validate 在门面入口执行（解析器本身只收集段），用 TryReadInfo 走完整链路。
        Assert.False(ImageCodec.TryReadInfo(jpeg, out _, out var error));
        Assert.Equal(DecodeError.UnsupportedComponentCount, error);
    }

    private static int FindAscii(byte[] data, string text)
    {
        var pattern = System.Text.Encoding.ASCII.GetBytes(text);
        for (var i = 0; i + pattern.Length <= data.Length; i++)
        {
            if (data.AsSpan(i, pattern.Length).SequenceEqual(pattern)) return i;
        }

        return -1;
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
