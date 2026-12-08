// IR-22（ADR-035）：精确编码大小测量。测量值与 TryEncode 的 bytesWritten 逐格式一致。
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Facade")]
public class EncodedSizeMeasureTests
{
    private const int Width = 16;
    private const int Height = 12;

    public static TheoryData<ImageFormat> Formats => new()
    {
        ImageFormat.Jpeg,
        ImageFormat.Png,
        ImageFormat.Gif,
        ImageFormat.Bmp,
        ImageFormat.Tiff,
        ImageFormat.Tga,
        ImageFormat.Pbm,
        ImageFormat.Qoi,
        ImageFormat.Webp,
        ImageFormat.Ico,
        ImageFormat.Cur,
    };

    [Theory]
    [MemberData(nameof(Formats))]
    public void Measure_MatchesBytesWritten(ImageFormat format)
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, Width, Height, 31);
        var bound = Math.Max(64 * 1024, ImageCodec.GetMaxEncodedSize(Width, Height, format));
        var destination = new byte[bound];
        Assert.True(Encode(format, rgba, destination, out var written), format.ToString());

        Assert.True(ImageCodec.TryMeasureEncodedSize(rgba, Width, Height, Width * 4, format, out var measured, out var error), $"{format}: {error}");
        Assert.Equal(written, measured);
    }

    [Fact]
    public void UnsupportedFormat_ReturnsInvalidArgument()
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, Width, Height, 31);
        Assert.False(ImageCodec.TryMeasureEncodedSize(rgba, Width, Height, Width * 4, ImageFormat.Exr, out var size, out var error));
        Assert.Equal(0, size);
        Assert.Equal(EncodeError.InvalidArgument, error);
    }

    private static bool Encode(ImageFormat format, byte[] rgba, byte[] destination, out int written) => format switch
    {
        ImageFormat.Jpeg => ImageCodec.TryEncodeJpeg(rgba, Width, Height, Width * 4, JpegEncodeOptions.Default, destination, out written, out _),
        ImageFormat.Png => ImageCodec.TryEncodePng(rgba, Width, Height, Width * 4, PngEncodeOptions.Default, destination, out written, out _),
        ImageFormat.Gif => ImageCodec.TryEncodeGif(rgba, Width, Height, Width * 4, GifEncodeOptions.Default, destination, out written, out _),
        ImageFormat.Bmp => ImageCodec.TryEncodeBmp(rgba, Width, Height, Width * 4, BmpEncodeOptions.Default, destination, out written, out _),
        ImageFormat.Tiff => ImageCodec.TryEncodeTiff(rgba, Width, Height, Width * 4, TiffEncodeOptions.Default, destination, out written, out _),
        ImageFormat.Tga => ImageCodec.TryEncodeTga(rgba, Width, Height, Width * 4, TgaEncodeOptions.Default, destination, out written, out _),
        ImageFormat.Pbm => ImageCodec.TryEncodePbm(rgba, Width, Height, Width * 4, PbmEncodeOptions.Default, destination, out written, out _),
        ImageFormat.Qoi => ImageCodec.TryEncodeQoi(rgba, Width, Height, Width * 4, destination, out written, out _),
        ImageFormat.Webp => ImageCodec.TryEncodeWebp(rgba, Width, Height, Width * 4, destination, out written, out _),
        ImageFormat.Ico => ImageCodec.TryEncodeIco(rgba, Width, Height, Width * 4, destination, out written, out _),
        ImageFormat.Cur => ImageCodec.TryEncodeCur(rgba, Width, Height, Width * 4, CurEncodeOptions.Default, destination, out written, out _),
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };
}
