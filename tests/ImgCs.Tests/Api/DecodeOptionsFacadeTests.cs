using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Facade")]
public class DecodeOptionsFacadeTests
{
    private const int Width = 7;
    private const int Height = 5;

    public static TheoryData<ImageFormat> Formats => new()
    {
        ImageFormat.Jpeg,
        ImageFormat.Png,
        ImageFormat.Qoi,
        ImageFormat.Pbm,
        ImageFormat.Bmp,
        ImageFormat.Tga,
        ImageFormat.Gif,
        ImageFormat.Tiff,
        ImageFormat.Webp,
    };

    [Theory]
    [MemberData(nameof(Formats))]
    public void TryReadInfo_StrictDimensionLimit_RejectsAfterHeaderParse(ImageFormat format)
    {
        var encoded = Encode(format);
        var options = new DecodeOptions { MaxEdge = Width - 1 };

        Assert.False(ImageCodec.TryReadInfo(encoded, out var info, out var error, options));
        Assert.Equal(DecodeError.DimensionTooLarge, error);
        Assert.Equal(default, info);
    }

    [Fact]
    public void TryReadInfo_InputLimit_RejectsBeforeParsing()
    {
        var encoded = Encode(ImageFormat.Png);
        var options = new DecodeOptions { MaxInputBytes = encoded.Length - 1 };

        Assert.False(ImageCodec.TryReadInfo(encoded, out var info, out var error, options));
        Assert.Equal(DecodeError.DimensionTooLarge, error);
        Assert.Equal(default, info);
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public void TryDecodeInto_StrictDimensionLimit_RejectsBeforeDecode(ImageFormat format)
    {
        var encoded = Encode(format);
        var options = new DecodeOptions { MaxEdge = Width - 1 };
        var destination = new byte[Width * Height * 4];

        Assert.False(ImageCodec.TryDecodeInto(encoded, destination, Width * 4, out _, out var error, options));
        Assert.Equal(DecodeError.DimensionTooLarge, error);
    }

    [Fact]
    public void TryDecodeInto_InputLimit_RejectsBeforeDecode()
    {
        var encoded = Encode(ImageFormat.Png);
        var options = new DecodeOptions { MaxInputBytes = encoded.Length - 1 };

        Assert.False(ImageCodec.TryDecodeInto(encoded, new byte[Width * Height * 4], Width * 4, out _, out var error, options));
        Assert.Equal(DecodeError.DimensionTooLarge, error);
    }

    [Fact]
    public void TryDecodeInto_TargetTooSmall_UsesSharedCapacityRule()
    {
        var encoded = Encode(ImageFormat.Png);
        Assert.False(ImageCodec.TryDecodeInto(encoded, new byte[16], Width * 4, out _, out var error, DecodeOptions.Default));
        Assert.Equal(DecodeError.DestinationTooSmall, error);
    }

    [Fact]
    public void TryDecodeInto_OptionsNamedArguments_Compile()
    {
        var encoded = Encode(ImageFormat.Qoi);
        var destination = new byte[Width * Height * 4];
        Assert.True(ImageCodec.TryDecodeInto(
            data: encoded,
            destination: destination,
            destinationStride: Width * 4,
            info: out _,
            error: out var error,
            options: DecodeOptions.Default));
        Assert.Equal(DecodeError.None, error);
    }

    [Fact]
    public void TryReadPageCount_InputLimit_RejectsBeforeWalk()
    {
        // A-2：页查询与其他入口共用约束类选项（MaxInputBytes）。
        var tiff = MultiPageTiffWriter.Write([(new byte[6 * 4 * 3], 6, 4)]);
        var options = new DecodeOptions { MaxInputBytes = tiff.Length - 1 };

        Assert.False(ImageCodec.TryReadPageCount(tiff, out var count, out var error, options));
        Assert.Equal(DecodeError.DimensionTooLarge, error);
        Assert.Equal(0, count);
    }

    [Fact]
    public void TryReadPageInfo_DimensionLimit_RejectsAfterParse()
    {
        // A-2：与 TryReadInfo 同口径，收紧 MaxEdge 后逐页读头同样拒绝。
        var tiff = MultiPageTiffWriter.Write([(new byte[6 * 4 * 3], 6, 4)]);
        var options = new DecodeOptions { MaxEdge = 3 };

        Assert.False(ImageCodec.TryReadPageInfo(tiff, 0, out var info, out var error, options));
        Assert.Equal(DecodeError.DimensionTooLarge, error);
        Assert.Equal(default, info);
    }

    private static bool TryEncode(byte[] rgba, ImageFormat format, byte[] destination, out int written, out EncodeError error)
    {
        return format switch
        {
            ImageFormat.Jpeg => ImageCodec.TryEncodeJpeg(rgba, Width, Height, Width * 4, JpegEncodeOptions.Default, destination, out written, out error),
            ImageFormat.Png => ImageCodec.TryEncodePng(rgba, Width, Height, Width * 4, PngEncodeOptions.Default, destination, out written, out error),
            ImageFormat.Gif => ImageCodec.TryEncodeGif(rgba, Width, Height, Width * 4, GifEncodeOptions.Default, destination, out written, out error),
            ImageFormat.Bmp => ImageCodec.TryEncodeBmp(rgba, Width, Height, Width * 4, BmpEncodeOptions.Default, destination, out written, out error),
            ImageFormat.Tiff => ImageCodec.TryEncodeTiff(rgba, Width, Height, Width * 4, TiffEncodeOptions.Default, destination, out written, out error),
            ImageFormat.Webp => ImageCodec.TryEncodeWebp(rgba, Width, Height, Width * 4, destination, out written, out error),
            ImageFormat.Qoi => ImageCodec.TryEncodeQoi(rgba, Width, Height, Width * 4, destination, out written, out error),
            ImageFormat.Tga => ImageCodec.TryEncodeTga(rgba, Width, Height, Width * 4, TgaEncodeOptions.Default, destination, out written, out error),
            ImageFormat.Pbm => ImageCodec.TryEncodePbm(rgba, Width, Height, Width * 4, PbmEncodeOptions.Default, destination, out written, out error),
            _ => throw new ArgumentOutOfRangeException(nameof(format)),
        };
    }

    private static byte[] Encode(ImageFormat format)
    {
        var rgba = new byte[Width * Height * 4];
        for (var i = 0; i < rgba.Length; i += 4)
        {
            rgba[i] = 120;
            rgba[i + 1] = 140;
            rgba[i + 2] = 160;
            rgba[i + 3] = 255;
        }

        var buffer = new byte[ImageCodec.GetMaxEncodedSize(Width, Height, format)];
        Assert.True(TryEncode(rgba, format, buffer, out var written, out var error), error.ToString());
        return buffer.AsSpan(0, written).ToArray();
    }
}
