using ImgCs.Codecs.Tiff;

namespace ImgCs;

public static partial class ImageCodec
{
    /// <summary>浮点 TIFF 解码（SampleFormat=IEEEFP、32 位）；stride 以 float 计（ADR-016）。</summary>
    public static bool TryDecodeTiffFloat(ReadOnlySpan<byte> data, out float[] rgba, out ImageInfo info, out DecodeError error, in DecodeOptions options = default)
        => TiffCodec.TryDecodeFloat(data, out rgba, out info, out error, options);

    /// <summary>浮点 TIFF 编码（RGB float 条带，可选 Deflate）；stride 以 float 计，容量不足回填所需字节数。</summary>
    public static bool TryEncodeTiffFloat(
        ReadOnlySpan<float> rgba,
        int width,
        int height,
        int sourceStride,
        in TiffFloatEncodeOptions options,
        Span<byte> destination,
        out int bytesWritten,
        out EncodeError error)
        => TiffCodec.TryEncodeFloat(rgba, width, height, sourceStride, options, destination, out bytesWritten, out error);

    /// <summary>浮点 TIFF 编码上界。</summary>
    public static int GetMaxEncodedSizeTiffFloat(int width, int height) => TiffCodec.GetMaxEncodedSizeFloat(width, height);
}
