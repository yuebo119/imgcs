using System;
using System.IO;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "ApiCompatibility")]
public class ApiCompatibilityTests
{
    private delegate bool ReadInfoSignature(ReadOnlySpan<byte> data, out ImageInfo info, out DecodeError error);
    private delegate bool DecodeIntoSignature(ReadOnlySpan<byte> data, Span<byte> destination, int destinationStride, out ImageInfo info, out DecodeError error);
    private delegate bool DecodeSpanSignature(ReadOnlySpan<byte> data, out byte[] rgba, out ImageInfo info, out DecodeError error);
    private delegate bool DecodeStreamSignature(Stream source, out byte[] rgba, out ImageInfo info, out DecodeError error);
    private delegate bool EncodeSpanSignature(ReadOnlySpan<byte> rgba, int width, int height, int sourceStride, ImageFormat format, EncodeOptions? options, Span<byte> destination, out int bytesWritten, out EncodeError error);
    private delegate bool EncodeStreamSignature(ReadOnlySpan<byte> rgba, int width, int height, int sourceStride, ImageFormat format, EncodeOptions? options, Stream destination, out int bytesWritten, out EncodeError error);
    private delegate bool ReadInfoOptionsSignature(ReadOnlySpan<byte> data, out ImageInfo info, out DecodeError error, DecodeOptions options);
    private delegate bool DecodeIntoOptionsSignature(ReadOnlySpan<byte> data, Span<byte> destination, int destinationStride, out ImageInfo info, out DecodeError error, DecodeOptions options);

    [Fact]
    public void LegacyFacadeSignatures_RemainBindable()
    {
        ReadInfoSignature readInfo = ImageCodec.TryReadInfo;
        DecodeIntoSignature decodeInto = ImageCodec.TryDecodeInto;
        DecodeSpanSignature decodeSpan = ImageCodec.TryDecode;
        DecodeStreamSignature decodeStream = ImageCodec.TryDecode;
        EncodeSpanSignature encodeSpan = ImageCodec.TryEncode;
        EncodeStreamSignature encodeStream = ImageCodec.TryEncode;

        Assert.NotNull(readInfo);
        Assert.NotNull(decodeInto);
        Assert.NotNull(decodeSpan);
        Assert.NotNull(decodeStream);
        Assert.NotNull(encodeSpan);
        Assert.NotNull(encodeStream);

        ReadInfoOptionsSignature readInfoWithOptions = ImageCodec.TryReadInfo;
        DecodeIntoOptionsSignature decodeIntoWithOptions = ImageCodec.TryDecodeInto;
        Assert.NotNull(readInfoWithOptions);
        Assert.NotNull(decodeIntoWithOptions);
    }

    [Fact]
    public void LegacyNamedArguments_RemainAvailable()
    {
        byte[] source = [255, 0, 0, 255];
        var maxSize = ImageCodec.GetMaxEncodedSize(width: 1, height: 1, format: ImageFormat.Qoi, options: null);
        var product = new byte[maxSize];

        var encoded = ImageCodec.TryEncode(
            rgba: source,
            width: 1,
            height: 1,
            sourceStride: 4,
            format: ImageFormat.Qoi,
            options: null,
            destination: product,
            bytesWritten: out var written,
            error: out var encodeError);

        Assert.True(encoded, encodeError.ToString());
        Assert.True(ImageCodec.TryReadInfo(data: product.AsSpan(0, written), info: out var info, error: out var readError), readError.ToString());
        Assert.Equal(ImageFormat.Qoi, info.Format);
        Assert.True(ImageCodec.TryDecodeInto(data: product.AsSpan(0, written), destination: source, destinationStride: 4, info: out _, error: out var decodeError), decodeError.ToString());
    }
}
