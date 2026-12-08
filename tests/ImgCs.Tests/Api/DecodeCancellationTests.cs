// IR-21（ADR-035）：解码取消。已取消的令牌返回 Cancelled 且不产出半成品；
// 默认 None 路径行为不变。
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Facade")]
public class DecodeCancellationTests
{
    private const int Width = 32;
    private const int Height = 24;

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
    };

    [Theory]
    [MemberData(nameof(Formats))]
    public void CancelledToken_ReturnsCancelledAndNoPixels(ImageFormat format)
    {
        var encoded = Encode(format, out var written);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var options = new DecodeOptions { CancellationToken = cts.Token };

        Assert.False(ImageCodec.TryDecode(encoded.AsSpan(0, written), out var pixels, out _, out var error, options));
        Assert.Equal(DecodeError.Cancelled, error);
        Assert.Empty(pixels);

        Assert.False(ImageCodec.TryDecodeInto(encoded.AsSpan(0, written), new byte[Width * Height * 4], Width * 4, out _, out var intoError, options));
        Assert.Equal(DecodeError.Cancelled, intoError);
    }

    [Fact]
    public void DefaultToken_DecodesNormally()
    {
        var encoded = Encode(ImageFormat.Png, out var written);
        Assert.True(ImageCodec.TryDecode(encoded.AsSpan(0, written), out var pixels, out var info, out var error), error.ToString());
        Assert.Equal(Width, info.Width);
        Assert.Equal(Width * Height * 4, pixels.Length);
    }

    [Fact]
    public void NotCancelledToken_MatchesDefault()
    {
        var encoded = Encode(ImageFormat.Png, out var written);
        using var cts = new CancellationTokenSource();
        var withToken = new DecodeOptions { CancellationToken = cts.Token };

        Assert.True(ImageCodec.TryDecode(encoded.AsSpan(0, written), out var a, out _, out var e1), e1.ToString());
        Assert.True(ImageCodec.TryDecode(encoded.AsSpan(0, written), out var b, out _, out var e2, withToken), e2.ToString());
        Assert.True(a.AsSpan().SequenceEqual(b));
    }

    private static byte[] Encode(ImageFormat format, out int written)
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, Width, Height, 37);
        var destination = new byte[Math.Max(64 * 1024, ImageCodec.GetMaxEncodedSize(Width, Height, format))];
        var ok = format switch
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
            _ => throw new ArgumentOutOfRangeException(nameof(format)),
        };

        Assert.True(ok, format.ToString());
        return destination;
    }
}
