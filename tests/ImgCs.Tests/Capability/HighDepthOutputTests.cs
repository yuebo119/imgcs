// 16 位输出布局（ADR-018）：Rgba64 / Rgb48 / Gray16。
// 判据是「8 位升 16 位用 v*257 铺满全范围」与「容量按目标 bpp 校验」。
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "PixelFormat")]
public class HighDepthOutputTests
{
    private static byte[] EncodePng(int width, int height)
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, width, height, 31);
        var png = new byte[ImgCs.ImageCodec.GetMaxEncodedSize(width, height, ImgCs.ImageFormat.Png)];
        Assert.True(ImgCs.ImageCodec.TryEncodePng(rgba, width, height, width * 4, ImgCs.PngEncodeOptions.Default, png, out var written, out var error), error.ToString());
        return png.AsSpan(0, written).ToArray();
    }

    [Theory]
    [InlineData(ImgCs.PixelFormat.Rgba64, 8)]
    [InlineData(ImgCs.PixelFormat.Rgb48, 6)]
    [InlineData(ImgCs.PixelFormat.Gray16, 2)]
    public void BytesPerPixel_Reports16BitWidths(ImgCs.PixelFormat format, int expected)
    {
        Assert.Equal(expected, ImgCs.ImageCodec.GetBytesPerPixel(format));
    }

    [Theory]
    [InlineData(ImgCs.PixelFormat.Rgba64, 16)]
    [InlineData(ImgCs.PixelFormat.Rgb48, 16)]
    [InlineData(ImgCs.PixelFormat.Gray16, 16)]
    [InlineData(ImgCs.PixelFormat.Rgba32, 8)]
    [InlineData(ImgCs.PixelFormat.Gray8, 8)]
    public void BitsPerChannel_MatchesLayout(ImgCs.PixelFormat format, int expectedBits)
    {
        // 位深 = 每像素字节数 × 8 ÷ 通道数。用 bpp 反推可验证 16 位布局的
        // 「字节数翻倍」与「位深翻倍」是同一件事，而不是各自硬编码。
        var bpp = ImgCs.ImageCodec.GetBytesPerPixel(format);
        var channels = format switch
        {
            ImgCs.PixelFormat.Rgba64 => 4,
            ImgCs.PixelFormat.Rgb48 => 3,
            ImgCs.PixelFormat.Gray16 => 1,
            ImgCs.PixelFormat.Rgba32 or ImgCs.PixelFormat.Bgra32 => 4,
            ImgCs.PixelFormat.Rgb24 or ImgCs.PixelFormat.Bgr24 => 3,
            _ => 1,
        };
        Assert.Equal(expectedBits, bpp * 8 / channels);
    }

    [Fact]
    public void Rgba64_Scales8BitToFullRange()
    {
        var width = 4;
        var height = 2;
        var png = EncodePng(width, height);

        // 先取 RGBA8 作为期望来源。
        Assert.True(ImgCs.ImageCodec.TryDecode(png, out var rgba8, out var info, out var e1), e1.ToString());
        Assert.Equal(width, info.Width);

        var target = new byte[width * height * 8];
        var options = new ImgCs.DecodeOptions { PixelFormat = ImgCs.PixelFormat.Rgba64 };
        Assert.True(ImgCs.ImageCodec.TryDecodeInto(png, target, width * 8, out var outInfo, out var e2, options), e2.ToString());
        Assert.Equal(width, outInfo.Width);
        Assert.Equal(height, outInfo.Height);

        // 每个 8 位值 v 必须映射到 v * 257。
        for (var i = 0; i < width * height * 4; i++)
        {
            var expected = (ushort)(rgba8[i] * 257);
            var actual = (ushort)(target[i * 2] | (target[i * 2 + 1] << 8));
            Assert.Equal(expected, actual);
        }
    }

    [Fact]
    public void Rgba64_EndpointsMapExactly()
    {
        // 0 → 0、255 → 65535：端点必须精确，否则「铺满全范围」的说法不成立。
        // 用 BMP（无色彩转换）避免 JPEG/PNG 路径的色度影响。
        var rgba = new byte[] { 0, 255, 0, 255, 255, 0, 255, 255 }; // 2 像素
        var bmp = new byte[ImgCs.ImageCodec.GetMaxEncodedSize(2, 1, ImgCs.ImageFormat.Bmp)];
        Assert.True(ImgCs.ImageCodec.TryEncodeBmp(rgba, 2, 1, 8, new ImgCs.BmpEncodeOptions { Force32Bit = true }, bmp, out var written, out _));

        var target = new byte[2 * 8];
        var options = new ImgCs.DecodeOptions { PixelFormat = ImgCs.PixelFormat.Rgba64 };
        Assert.True(ImgCs.ImageCodec.TryDecodeInto(bmp.AsSpan(0, written), target, 16, out _, out var error, options), error.ToString());

        // 像素 0：R=0, G=255, B=0, A=255
        Assert.Equal(0, target[0] | (target[1] << 8));
        Assert.Equal(65535, target[2] | (target[3] << 8));
        Assert.Equal(0, target[4] | (target[5] << 8));
        Assert.Equal(65535, target[6] | (target[7] << 8));

        // 像素 1：R=255, G=0, B=255, A=255
        Assert.Equal(65535, target[8] | (target[9] << 8));
        Assert.Equal(0, target[10] | (target[11] << 8));
        Assert.Equal(65535, target[12] | (target[13] << 8));
        Assert.Equal(65535, target[14] | (target[15] << 8));
    }

    [Fact]
    public void Rgb48_DropsAlphaAndKeepsOrder()
    {
        var width = 3;
        var height = 1;
        var rgba = new byte[]
        {
            10, 20, 30, 40,
            50, 60, 70, 80,
            90, 100, 110, 120,
        };
        var png = new byte[ImgCs.ImageCodec.GetMaxEncodedSize(width, height, ImgCs.ImageFormat.Png)];
        Assert.True(ImgCs.ImageCodec.TryEncodePng(rgba, width, height, width * 4, ImgCs.PngEncodeOptions.Default, png, out var written, out _));

        var target = new byte[width * height * 6];
        var options = new ImgCs.DecodeOptions { PixelFormat = ImgCs.PixelFormat.Rgb48 };
        Assert.True(ImgCs.ImageCodec.TryDecodeInto(png.AsSpan(0, written), target, width * 6, out _, out var error, options), error.ToString());

        // 8→16 位升位是 v*257（PixelOps 注释与实现），PNG 无损往返后各通道应精确等于该值；
        // 断言具体值而非值域，否则通道顺序错、alpha 占位错都能通过。
        Assert.Equal(18, target.Length);
        var expected = new ushort[]
        {
            10 * 257, 20 * 257, 30 * 257,
            50 * 257, 60 * 257, 70 * 257,
            90 * 257, 100 * 257, 110 * 257,
        };
        for (var x = 0; x < width * 3; x++)
        {
            Assert.Equal(expected[x], target[x * 2] | (target[x * 2 + 1] << 8));
        }
    }

    [Fact]
    public void Gray16_TakesRedChannel()
    {
        var width = 2;
        var height = 1;
        var rgba = new byte[] { 200, 10, 20, 255, 100, 30, 40, 255 };
        var png = new byte[ImgCs.ImageCodec.GetMaxEncodedSize(width, height, ImgCs.ImageFormat.Png)];
        Assert.True(ImgCs.ImageCodec.TryEncodePng(rgba, width, height, width * 4, ImgCs.PngEncodeOptions.Default, png, out var written, out _));

        // 先取 RGBA8 的 R 通道作为期望。
        Assert.True(ImgCs.ImageCodec.TryDecode(png.AsSpan(0, written), out var rgba8, out _, out _));

        var target = new byte[width * height * 2];
        var options = new ImgCs.DecodeOptions { PixelFormat = ImgCs.PixelFormat.Gray16 };
        Assert.True(ImgCs.ImageCodec.TryDecodeInto(png.AsSpan(0, written), target, width * 2, out _, out _, options));

        for (var x = 0; x < width; x++)
        {
            var expected = (ushort)(rgba8[x * 4] * 257);
            var actual = (ushort)(target[x * 2] | (target[x * 2 + 1] << 8));
            Assert.Equal(expected, actual);
        }
    }

    [Fact]
    public void Rgba64_AllocatedDecodeReturnsDoubleSizedBuffer()
    {
        var png = EncodePng(5, 3);
        var options = new ImgCs.DecodeOptions { PixelFormat = ImgCs.PixelFormat.Rgba64 };
        Assert.True(ImgCs.ImageCodec.TryDecode(png, out var pixels, out var info, out var error, options), error.ToString());
        Assert.Equal(5 * 3 * 8, pixels.Length);
        Assert.Equal(5, info.Width);
        Assert.Equal(3, info.Height);
    }

    [Fact]
    public void Rgba64_DestinationTooSmallWhenStrideIs8Bit()
    {
        var png = EncodePng(4, 2);
        // 按 8 位 stride 给 16 位布局的缓冲：必须判 DestinationTooSmall 而非越界写。
        var target = new byte[4 * 2 * 4];
        var options = new ImgCs.DecodeOptions { PixelFormat = ImgCs.PixelFormat.Rgba64 };
        Assert.False(ImgCs.ImageCodec.TryDecodeInto(png, target, 4 * 4, out _, out var error, options));
        Assert.Equal(ImgCs.DecodeError.DestinationTooSmall, error);
    }

    [Fact]
    public void ExistingEightBitLayouts_Unchanged()
    {
        // 回归：新增 16 位成员不应改变 8 位布局的 bpp 与输出。
        var png = EncodePng(4, 4);
        Assert.Equal(4, ImgCs.ImageCodec.GetBytesPerPixel(ImgCs.PixelFormat.Rgba32));
        Assert.Equal(4, ImgCs.ImageCodec.GetBytesPerPixel(ImgCs.PixelFormat.Bgra32));
        Assert.Equal(3, ImgCs.ImageCodec.GetBytesPerPixel(ImgCs.PixelFormat.Rgb24));
        Assert.Equal(3, ImgCs.ImageCodec.GetBytesPerPixel(ImgCs.PixelFormat.Bgr24));
        Assert.Equal(1, ImgCs.ImageCodec.GetBytesPerPixel(ImgCs.PixelFormat.Gray8));

        Assert.True(ImgCs.ImageCodec.TryDecode(png, out var defaultPixels, out _, out _));
        Assert.True(ImgCs.ImageCodec.TryDecode(png, out var explicitPixels, out _, out _, new ImgCs.DecodeOptions { PixelFormat = ImgCs.PixelFormat.Rgba32 }));
        Assert.Equal(defaultPixels, explicitPixels);
    }

    [Fact]
    public void UnknownPixelFormat_ReturnsZeroBytesPerPixel()
    {
        Assert.Equal(0, ImgCs.ImageCodec.GetBytesPerPixel((ImgCs.PixelFormat)200));
    }

    // 16 位源请求 16 位布局：PNG 自 ADR-035（IR-11）起直出，不再经 RGBA8 中转；
    // 其余格式仍显式拒绝（ADR-022 决策 3）。
    [Theory]
    [InlineData(ImgCs.PixelFormat.Rgba64)]
    [InlineData(ImgCs.PixelFormat.Rgb48)]
    [InlineData(ImgCs.PixelFormat.Gray16)]
    public void SixteenBitLayout_From16BitSource_DirectOutputs(ImgCs.PixelFormat format)
    {
        var width = 3;
        var height = 2;
        var png = PngTestWriter.Build16BitRgba(width, height);

        var bpp = ImgCs.ImageCodec.GetBytesPerPixel(format);
        var target = new byte[width * bpp * height];
        var options = new ImgCs.DecodeOptions { PixelFormat = format };

        Assert.True(ImgCs.ImageCodec.TryDecodeInto(png, target, width * bpp, out var info, out var error, options), error.ToString());
        Assert.Equal(16, info.BitsPerChannel);
        Assert.Equal(width, info.Width);
        Assert.Equal(height, info.Height);
    }

    [Fact]
    public void AllocatedSixteenBitDecode_From16BitSource_ReturnsDoubleSizedBuffer()
    {
        var png = PngTestWriter.Build16BitRgba(3, 2);
        var options = new ImgCs.DecodeOptions { PixelFormat = ImgCs.PixelFormat.Rgba64 };

        Assert.True(ImgCs.ImageCodec.TryDecode(png, out var pixels, out _, out var error, options), error.ToString());
        Assert.Equal(3 * 2 * 8, pixels.Length);
    }

    [Fact]
    public void EightBitOutput_From16BitSource_StillDecodes()
    {
        var width = 3;
        var height = 2;
        var png = PngTestWriter.Build16BitRgba(width, height);

        var target = new byte[width * 4 * height];
        Assert.True(ImgCs.ImageCodec.TryDecodeInto(png, target, width * 4, out var info, out var error), error.ToString());
        Assert.Equal(16, info.BitsPerChannel);
        Assert.Equal(width, info.Width);
        Assert.Equal(height, info.Height);
    }

    [Fact]
    public void SixteenBitLayout_From16BitSource_DirectPathSkipsRgba8Intermediate()
    {
        // 直出路径（IR-11）只分配 inflate 缓冲（池化）与行缓冲，不分配整图 RGBA8 中转（262144 B）。
        const int width = 256;
        const int height = 256;
        var png = PngTestWriter.Build16BitRgba(width, height);
        var target = new byte[width * height * 8];
        var options = new ImgCs.DecodeOptions { PixelFormat = ImgCs.PixelFormat.Rgba64 };

        Assert.True(ImgCs.ImageCodec.TryDecodeInto(png, target, width * 8, out _, out _, options));

        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.True(ImgCs.ImageCodec.TryDecodeInto(png, target, width * 8, out _, out var error, options), error.ToString());
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(allocated < width * height * 4,
            $"分配 {allocated} B，应小于整图 RGBA8 中转 {width * height * 4} B（直出路径未生效？）");
    }
}
