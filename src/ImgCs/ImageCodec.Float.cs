// 浮点像素入口（ADR-014 / ADR-016）：TIFF（SampleFormat=IEEEFP、32 位）与 EXR 共用一套命名。
// 解码按魔数分派；编码按选项类型确定目标格式；上界须显式给格式（编码前还没有数据可探测）。
using ImgCs.Codecs.Exr;
using ImgCs.Codecs.Tiff;
using ImgCs.Core.Capabilities;

namespace ImgCs;

public static partial class ImageCodec
{
    /// <summary>
    /// 解码浮点图像为新建的 RGBA float 缓冲。支持 TIFF（32 位 IEEE 浮点）与 EXR；
    /// EXR 的 half 通道精确转为 float。整数 TIFF 与非浮点格式返回
    /// <see cref="DecodeError.UnsupportedFeature"/>。
    /// </summary>
    public static bool TryDecodeFloat(
        ReadOnlySpan<byte> data,
        out float[] rgba,
        out ImageInfo info,
        out DecodeError error,
        in DecodeOptions options = default)
    {
        rgba = [];
        info = default;
        var format = FormatDetector.Detect(data);
        if (format == ImageFormat.Unknown)
        {
            error = DecodeError.InvalidSignature;
            return false;
        }

        if (!CodecCapabilityTable.SupportsDecode(format, DecodeCapability.Float32))
        {
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        switch (format)
        {
            case ImageFormat.Tiff:
                return TiffCodec.TryDecodeFloat(data, out rgba, out info, out error, options);
            case ImageFormat.Exr:
                return DecodeExrAllocated(data, out rgba, out info, out error, options);
            default:
                error = DecodeError.UnsupportedFeature;
                return false;
        }
    }

    /// <summary>
    /// 解码浮点图像到调用方缓冲；<paramref name="destinationStride"/> 以 float 计
    /// （行跨度 = 每行 float 个数）。容量不足返回 <see cref="DecodeError.DestinationTooSmall"/>。
    /// </summary>
    public static bool TryDecodeFloatInto(
        ReadOnlySpan<byte> data,
        Span<float> destination,
        int destinationStride,
        out ImageInfo info,
        out DecodeError error,
        in DecodeOptions options = default)
    {
        info = default;
        var format = FormatDetector.Detect(data);
        if (format == ImageFormat.Unknown)
        {
            error = DecodeError.InvalidSignature;
            return false;
        }

        if (!CodecCapabilityTable.SupportsDecode(format, DecodeCapability.Float32))
        {
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        switch (format)
        {
            case ImageFormat.Tiff:
                return TiffCodec.TryDecodeFloatInto(data, destination, destinationStride, out info, out error, options);
            case ImageFormat.Exr:
                return ExrCodec.TryDecode(data, destination, destinationStride, options, out info, out error);
            default:
                error = DecodeError.UnsupportedFeature;
                return false;
        }
    }

    /// <summary>编码 RGBA float 为 TIFF（RGB float 条带，可选 Deflate）；stride 以 float 计。</summary>
    public static bool TryEncodeFloat(
        ReadOnlySpan<float> rgba,
        int width,
        int height,
        int sourceStride,
        in TiffFloatEncodeOptions options,
        Span<byte> destination,
        out int bytesWritten,
        out EncodeError error)
        => TiffCodec.TryEncodeFloat(rgba, width, height, sourceStride, options, destination, out bytesWritten, out error);

    /// <summary>编码 RGBA float 为 EXR；stride 以 float 计。</summary>
    public static bool TryEncodeFloat(
        ReadOnlySpan<float> rgba,
        int width,
        int height,
        int sourceStride,
        in ExrEncodeOptions options,
        Span<byte> destination,
        out int bytesWritten,
        out EncodeError error)
        => ExrCodec.TryEncode(rgba, width, height, sourceStride, options.PixelType, options.Compression, destination, out bytesWritten, out error);

    /// <summary>浮点编码上界；格式须为 TIFF 或 EXR，其它返回 0。</summary>
    public static int GetMaxEncodedSizeFloat(int width, int height, ImageFormat format)
    {
        if (!DecodeOptions.Default.IsValid(width, height)) return 0;

        return format switch
        {
            ImageFormat.Tiff => TiffCodec.GetMaxEncodedSizeFloat(width, height),
            ImageFormat.Exr => ExrCodec.GetMaxEncodedSize(width, height),
            _ => 0,
        };
    }

    private static bool DecodeExrAllocated(
        ReadOnlySpan<byte> data,
        out float[] rgba,
        out ImageInfo info,
        out DecodeError error,
        in DecodeOptions options)
    {
        rgba = [];
        if (!ExrCodec.TryReadInfo(data, options, out info, out error)) return false;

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
}
