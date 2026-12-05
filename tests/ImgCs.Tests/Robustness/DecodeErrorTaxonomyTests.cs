// S-14/S-15（ADR-027）：错误码分类的统一判据。
// 长度不足一律 Truncated（含完全空输入），魔数不符一律 InvalidSignature；
// 只有「头部可读但图像块缺失」才用 Incomplete。
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Robustness")]
public class DecodeErrorTaxonomyTests
{
    public static IEnumerable<object[]> Formats() =>
    [
        new object[] { "png" },
        new object[] { "jpeg" },
        new object[] { "gif" },
        new object[] { "bmp" },
        new object[] { "tiff" },
        new object[] { "webp" },
        new object[] { "qoi" },
        new object[] { "tga" },
        new object[] { "pbm" },
        new object[] { "ico" },
    ];

    [Theory]
    [MemberData(nameof(Formats))]
    public void HalfLength_ReportsTruncated(string format)
    {
        var full = Encode(format);
        var half = full.AsSpan(0, full.Length / 2).ToArray();
        Assert.True(half.Length > 0);

        Assert.Equal(DecodeError.Truncated, DecodeErrorOf(half));
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public void EmptyInput_ReportsTruncated(string format)
    {
        Assert.NotNull(format);
        Assert.Equal(DecodeError.Truncated, DecodeErrorOf([]));
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public void CorruptedSignature_ReportsInvalidSignature(string format)
    {
        // TGA 无魔数（首字节是 ID 长度字段），翻转首字节不构成可判定的签名错误。
        if (format == "tga") return;

        var full = Encode(format);
        full[0] ^= 0xFF;

        Assert.Equal(DecodeError.InvalidSignature, DecodeErrorOf(full));
    }

    [Fact]
    public void Exr_HalfLength_ReportsTruncated()
    {
        const int width = 32;
        const int height = 16;
        var rgba = new float[width * height * 4];
        for (var i = 0; i < rgba.Length; i++) rgba[i] = (i % 97) / 97f;

        var bound = ImageCodec.GetMaxEncodedSizeFloat(width, height, ImageFormat.Exr);
        var destination = new byte[bound];
        Assert.True(
            ImageCodec.TryEncodeFloat(rgba, width, height, width * 4, ExrEncodeOptions.Default, destination, out var written, out var error),
            error.ToString());

        var half = destination.AsSpan(0, written / 2).ToArray();
        Assert.Equal(DecodeError.Truncated, FloatDecodeErrorOf(half));
    }

    [Fact]
    public void Exr_EmptyInput_ReportsTruncated()
    {
        Assert.Equal(DecodeError.Truncated, FloatDecodeErrorOf([]));
    }

    private static DecodeError FloatDecodeErrorOf(byte[] data)
    {
        Assert.False(ImageCodec.TryDecodeFloatInto(data, new float[32 * 16 * 4], 32 * 4, out _, out var error, DecodeOptions.Default));
        return error;
    }

    private static DecodeError DecodeErrorOf(byte[] data)
    {
        Assert.False(ImageCodec.TryDecodeInto(data, new byte[32 * 16 * 4], 32 * 4, out _, out var error, DecodeOptions.Default));
        return error;
    }

    private static byte[] Encode(string format)
    {
        const int width = 32;
        const int height = 16;
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 7);

        switch (format)
        {
            case "png":
                return EncodeVia((dest, out written, out error) =>
                    ImageCodec.TryEncodePng(rgba, width, height, width * 4, PngEncodeOptions.Default, dest, out written, out error), ImageFormat.Png);
            case "jpeg":
                return EncodeVia((dest, out written, out error) =>
                    ImageCodec.TryEncodeJpeg(rgba, width, height, width * 4, JpegEncodeOptions.Default, dest, out written, out error), ImageFormat.Jpeg);
            case "gif":
                return EncodeVia((dest, out written, out error) =>
                    ImageCodec.TryEncodeGif(rgba, width, height, width * 4, GifEncodeOptions.Default, dest, out written, out error), ImageFormat.Gif);
            case "bmp":
                return EncodeVia((dest, out written, out error) =>
                    ImageCodec.TryEncodeBmp(rgba, width, height, width * 4, BmpEncodeOptions.Default, dest, out written, out error), ImageFormat.Bmp);
            case "tiff":
                return EncodeVia((dest, out written, out error) =>
                    ImageCodec.TryEncodeTiff(rgba, width, height, width * 4, TiffEncodeOptions.Default, dest, out written, out error), ImageFormat.Tiff);
            case "webp":
                return EncodeVia((dest, out written, out error) =>
                    ImageCodec.TryEncodeWebp(rgba, width, height, width * 4, dest, out written, out error), ImageFormat.Webp);
            case "qoi":
                return EncodeVia((dest, out written, out error) =>
                    ImageCodec.TryEncodeQoi(rgba, width, height, width * 4, dest, out written, out error), ImageFormat.Qoi);
            case "tga":
                return EncodeVia((dest, out written, out error) =>
                    ImageCodec.TryEncodeTga(rgba, width, height, width * 4, TgaEncodeOptions.Default, dest, out written, out error), ImageFormat.Tga);
            case "pbm":
                return EncodeVia((dest, out written, out error) =>
                    ImageCodec.TryEncodePbm(rgba, width, height, width * 4, PbmEncodeOptions.Default, dest, out written, out error), ImageFormat.Pbm);
            case "ico":
                return EncodeVia((dest, out written, out error) =>
                    ImageCodec.TryEncodeIco(rgba, width, height, width * 4, dest, out written, out error), ImageFormat.Ico);
            default:
                throw new ArgumentOutOfRangeException(nameof(format));
        }
    }

    private static byte[] EncodeVia(EncodeCallback callback, ImageFormat format)
    {
        var bound = ImageCodec.GetMaxEncodedSize(32, 16, format);
        var destination = new byte[bound];
        Assert.True(callback(destination, out var written, out var error), error.ToString());
        return destination.AsSpan(0, written).ToArray();
    }

    private delegate bool EncodeCallback(Span<byte> destination, out int bytesWritten, out EncodeError error);
}
