namespace ImgCs.Codecs.Exr;

internal static class ExrCodec
{
    public static bool TryReadInfo(ReadOnlySpan<byte> data, in DecodeOptions options, out ImageInfo info, out DecodeError error)
    {
        info = default;
        if (!options.IsInputLengthValid(data.Length))
        {
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        if (!ExrParser.TryParse(data, out var header, out error))
        {
            return false;
        }

        if (!options.IsValid(header.Width, header.Height))
        {
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        info = new ImageInfo(ImageFormat.Exr, header.Width, header.Height, (byte)header.BitsPerChannel, header.HasAlpha, isInterlaced: false);
        error = DecodeError.None;
        return true;
    }

    public static bool TryDecode(
        ReadOnlySpan<byte> data,
        Span<float> destination,
        int stride,
        in DecodeOptions options,
        out ImageInfo info,
        out DecodeError error)
    {
        info = default;
        if (!options.IsInputLengthValid(data.Length))
        {
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        if (!ExrParser.TryParse(data, out var header, out error))
        {
            return false;
        }

        if (!options.IsValid(header.Width, header.Height))
        {
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        if (!ExrDecoder.TryDecode(data, header, destination, stride, out error))
        {
            return false;
        }

        info = new ImageInfo(ImageFormat.Exr, header.Width, header.Height, (byte)header.BitsPerChannel, header.HasAlpha, isInterlaced: false);
        error = DecodeError.None;
        return true;
    }

    public static bool TryEncode(
        ReadOnlySpan<float> rgba,
        int width,
        int height,
        int stride,
        ExrPixelType pixelType,
        ExrCompression compression,
        Span<byte> destination,
        out int bytesWritten,
        out EncodeError error)
        => ExrEncoder.TryEncode(rgba, width, height, stride, pixelType, compression, destination, out bytesWritten, out error);

    public static int GetMaxEncodedSize(int width, int height) => ExrEncoder.GetMaxEncodedSize(width, height);
}
