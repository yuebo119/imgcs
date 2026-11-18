using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "FormatDetection")]
public class FormatDetectionTests
{
    [Fact]
    public void Detects_Jpeg()
    {
        Assert.Equal(ImageFormat.Jpeg, ImageCodec.DetectFormat([0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10]));
    }

    [Fact]
    public void Detects_Png()
    {
        Assert.Equal(ImageFormat.Png, ImageCodec.DetectFormat([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00]));
    }

    [Fact]
    public void Detects_Gif()
    {
        Assert.Equal(ImageFormat.Gif, ImageCodec.DetectFormat("GIF89a..."u8));
        Assert.Equal(ImageFormat.Gif, ImageCodec.DetectFormat("GIF87a..."u8));
    }

    [Fact]
    public void Detects_Bmp()
    {
        var header = BuildBmpHeader(2, 2);
        Assert.Equal(ImageFormat.Bmp, ImageCodec.DetectFormat(header));
    }

    [Fact]
    public void Detects_Tiff_BothEndiannesses()
    {
        Assert.Equal(ImageFormat.Tiff, ImageCodec.DetectFormat([0x49, 0x49, 0x2A, 0x00, 0x08]));
        Assert.Equal(ImageFormat.Tiff, ImageCodec.DetectFormat([0x4D, 0x4D, 0x00, 0x2A, 0x00]));
    }

    [Fact]
    public void Detects_Webp()
    {
        var data = new byte[16];
        "RIFF"u8.CopyTo(data);
        "WEBP"u8.CopyTo(data.AsSpan(8));
        Assert.Equal(ImageFormat.Webp, ImageCodec.DetectFormat(data));
    }

    [Fact]
    public void Detects_Qoi()
    {
        Assert.Equal(ImageFormat.Qoi, ImageCodec.DetectFormat("qoif..."u8));
    }

    [Fact]
    public void Detects_Tga_TrueColorHeader()
    {
        var header = BuildTgaHeader(imageType: 2, pixelDepth: 24, width: 16, height: 8);
        Assert.Equal(ImageFormat.Tga, ImageCodec.DetectFormat(header));
    }

    [Theory]
    [InlineData("P1 1 1\n0\n")]
    [InlineData("P2 1 1\n255\n0\n")]
    [InlineData("P3 1 1\n255\n0 0 0\n")]
    [InlineData("P4 1 1\n")]
    [InlineData("P5 1 1\n255\n")]
    [InlineData("P6 1 1\n255\n")]
    public void Detects_Netpbm_AllVariants(string asciiHeader)
    {
        var bytes = System.Text.Encoding.ASCII.GetBytes(asciiHeader);
        Assert.Equal(ImageFormat.Pbm, ImageCodec.DetectFormat(bytes));
    }

    [Fact]
    public void Rejects_TextStartingWithP()
    {
        Assert.Equal(ImageFormat.Unknown, ImageCodec.DetectFormat("Plain text"u8));
        Assert.Equal(ImageFormat.Unknown, ImageCodec.DetectFormat("P7\n"u8));
    }

    [Fact]
    public void TgaHeuristic_DoesNotClaimBmpData()
    {
        // BMP 头部第二个字节是 'M'（77），颜色表类型越界，TGA 启发式必须拒绝。
        var bmp = BuildBmpHeader(4, 4);
        Assert.Equal(ImageFormat.Bmp, ImageCodec.DetectFormat(bmp));
    }

    [Fact]
    public void TgaHeuristic_DoesNotClaimIconHeader()
    {
        // ICO/CUR：00 00 01 00，首版不识别为任何格式。
        Assert.Equal(ImageFormat.Unknown, ImageCodec.DetectFormat([0x00, 0x00, 0x01, 0x00, 0x01, 0x00]));
    }

    [Fact]
    public void TgaHeuristic_RejectsReservedDescriptorBits()
    {
        var header = BuildTgaHeader(imageType: 2, pixelDepth: 24, width: 2, height: 2);
        header[17] = 0x40; // 保留位非零
        Assert.NotEqual(ImageFormat.Tga, ImageCodec.DetectFormat(header));
    }

    [Fact]
    public void TgaHeuristic_RejectsUnknownImageType()
    {
        var header = BuildTgaHeader(imageType: 2, pixelDepth: 24, width: 2, height: 2);
        header[2] = 7; // 未定义的类型
        Assert.NotEqual(ImageFormat.Tga, ImageCodec.DetectFormat(header));
    }

    [Fact]
    public void ShortInput_ReturnsUnknown()
    {
        Assert.Equal(ImageFormat.Unknown, ImageCodec.DetectFormat([]));
        Assert.Equal(ImageFormat.Unknown, ImageCodec.DetectFormat([0xFF]));
        Assert.Equal(ImageFormat.Unknown, ImageCodec.DetectFormat([0xFF, 0xD8]));
    }

    [Fact]
    public void CapabilityMatrix_CoversAllNineFormatsBothDirections()
    {
        var supported = Enum.GetValues<ImageFormat>()
            .Where(format => format != ImageFormat.Unknown)
            .ToArray();

        Assert.Equal(ImageCodec.SupportedFormatCount, supported.Length);
        foreach (var format in supported)
        {
            Assert.True(ImageCodec.IsDecodeSupported(format), $"{format} 解码能力缺失");
            Assert.True(ImageCodec.IsEncodeSupported(format), $"{format} 编码能力缺失");
        }

        Assert.False(ImageCodec.IsDecodeSupported(ImageFormat.Unknown));
        Assert.False(ImageCodec.IsEncodeSupported(ImageFormat.Unknown));
    }

    private static byte[] BuildBmpHeader(int width, int height)
    {
        var data = new byte[54];
        data[0] = (byte)'B';
        data[1] = (byte)'M';
        WriteInt32LittleEndian(data, 14, 40); // BITMAPINFOHEADER
        WriteInt32LittleEndian(data, 18, width);
        WriteInt32LittleEndian(data, 22, height);
        return data;
    }

    private static byte[] BuildTgaHeader(int imageType, int pixelDepth, int width, int height)
    {
        var data = new byte[18];
        data[1] = 0; // 无颜色表
        data[2] = (byte)imageType;
        data[12] = (byte)(width & 0xFF);
        data[13] = (byte)(width >> 8);
        data[14] = (byte)(height & 0xFF);
        data[15] = (byte)(height >> 8);
        data[16] = (byte)pixelDepth;
        data[17] = 0x20; // 顶行优先
        return data;
    }

    private static void WriteInt32LittleEndian(byte[] data, int offset, int value)
    {
        data[offset] = (byte)value;
        data[offset + 1] = (byte)(value >> 8);
        data[offset + 2] = (byte)(value >> 16);
        data[offset + 3] = (byte)(value >> 24);
    }
}
