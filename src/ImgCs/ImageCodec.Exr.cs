using ImgCs.Codecs.Exr;
using ImgCs.Core;

namespace ImgCs;

public static partial class ImageCodec
{
    /// <summary>解码 EXR 为新建的 RGBA float 缓冲。half 通道精确转为 float。</summary>
    public static bool TryDecodeExr(
        ReadOnlySpan<byte> data,
        out float[] rgba,
        out ImageInfo info,
        out DecodeError error,
        in DecodeOptions options = default)
    {
        rgba = [];
        if (!ExrCodec.TryReadInfo(data, options, out info, out error))
        {
            return false;
        }

        var length = (long)info.Width * info.Height * 4;
        if (length > int.MaxValue)
        {
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        rgba = new float[(int)length];
        if (!ExrCodec.TryDecode(data, rgba, info.Width * 4, options, out info, out error))
        {
            rgba = [];
            return false;
        }

        return true;
    }

    /// <summary>解码 EXR 到调用方 float 缓冲；stride 以 float 计。</summary>
    public static bool TryDecodeExrInto(
        ReadOnlySpan<byte> data,
        Span<float> destination,
        int destinationStride,
        out ImageInfo info,
        out DecodeError error,
        in DecodeOptions options = default)
        => ExrCodec.TryDecode(data, destination, destinationStride, options, out info, out error);

    /// <summary>编码 RGBA float 为 EXR；stride 以 float 计。</summary>
    public static bool TryEncodeExr(
        ReadOnlySpan<float> rgba,
        int width,
        int height,
        int sourceStride,
        in ExrEncodeOptions options,
        Span<byte> destination,
        out int bytesWritten,
        out EncodeError error)
        => ExrCodec.TryEncode(rgba, width, height, sourceStride, options.PixelType, options.Compression, destination, out bytesWritten, out error);
}
