// 截断与畸形输入的稳健性补充用例（DoD 第 2、3 项）：BMP、PBM、TIFF。
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Robustness")]
public class RobustnessTests
{
    [Theory]
    [InlineData(ImageFormat.Bmp)]
    [InlineData(ImageFormat.Pbm)]
    [InlineData(ImageFormat.Tiff)]
    public void TruncatedStreams_FailWithoutExceptions(ImageFormat format)
    {
        const int width = 24;
        const int height = 18;
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, width, height, 71);
        var bound = ImageCodec.GetMaxEncodedSize(width, height, format, null);
        var encoded = new byte[bound];
        Assert.True(ImageCodec.TryEncode(rgba, width, height, width * 4, format, null, encoded, out var written, out var error), error.ToString());

        var destination = new byte[width * height * 4];
        foreach (var cut in new[] { 18, written / 2, written - 1 })
        {
            var ok = ImageCodec.TryDecodeInto(encoded.AsSpan(0, cut), destination, width * 4, out _, out var decodeError, DecodeOptions.Default);
            Assert.False(ok, $"{format} 截断到 {cut} 字节仍解码成功");
            Assert.NotEqual(DecodeError.None, decodeError);
        }
    }

    [Fact]
    public void Tiff_InvalidStripOffset_Fails()
    {
        // 手工构造最小 TIFF：偏移指向文件外，解析必须失败而非抛异常。
        var tiff = new byte[]
        {
            0x49, 0x49, 0x2A, 0x00, 0x08, 0x00, 0x00, 0x00,
            0x03, 0x00,
            0x00, 0x01, 0x03, 0x00, 0x01, 0x00, 0x00, 0x00, 0x02, 0x00, 0x00, 0x00,
            0x01, 0x01, 0x03, 0x00, 0x01, 0x00, 0x00, 0x00, 0x02, 0x00, 0x00, 0x00,
            0x11, 0x01, 0x04, 0x00, 0x01, 0x00, 0x00, 0x00, 0xFF, 0xFF, 0x00, 0x00,
            0x00, 0x00, 0x00, 0x00,
        };

        Assert.False(ImageCodec.TryDecodeInto(tiff, new byte[4 * 4], 16, out _, out var error, DecodeOptions.Default));
        Assert.NotEqual(DecodeError.None, error);
    }

    [Fact]
    public void Bmp_ZeroWidth_Fails()
    {
        var bmp = new byte[54];
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        BitConverter.TryWriteBytes(bmp.AsSpan(2), 54);
        BitConverter.TryWriteBytes(bmp.AsSpan(10), 54);
        BitConverter.TryWriteBytes(bmp.AsSpan(14), 40);
        BitConverter.TryWriteBytes(bmp.AsSpan(18), 0); // 宽为 0
        BitConverter.TryWriteBytes(bmp.AsSpan(22), 4);
        BitConverter.TryWriteBytes(bmp.AsSpan(26), (short)1);
        BitConverter.TryWriteBytes(bmp.AsSpan(28), (short)24);

        Assert.False(ImageCodec.TryDecodeInto(bmp, new byte[64], 16, out _, out var error, DecodeOptions.Default));
        Assert.NotEqual(DecodeError.None, error);
    }
}
