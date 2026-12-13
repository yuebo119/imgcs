// 浮点像素入口（ADR-014 / ADR-016）：TIFF（SampleFormat=IEEEFP、32 位）与 EXR 共用一套命名。
// 解码走统一的 DecodeRequest float 域（ADR-022 决策 2）；编码按选项类型确定目标格式，
// 上界须显式给格式（编码前还没有数据可探测）。
using ImgCs.Codecs.Exr;
using ImgCs.Codecs.Tiff;
using ImgCs.Core;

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
        if (!TryDecodeCoreFloat(data, default, 0, DecodeMode.DecodeAllocate, options, out var result))
        {
            error = result.Error;
            return false;
        }

        rgba = result.AllocatedFloats!;
        info = result.Info;
        error = DecodeError.None;
        return true;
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
        if (!TryDecodeCoreFloat(data, destination, destinationStride, DecodeMode.DecodeInto, options, out var result))
        {
            error = result.Error;
            return false;
        }

        info = result.Info;
        error = DecodeError.None;
        return true;
    }

    /// <summary>编码 RGBA float 为 TIFF（RGB float 条带，可选 Deflate）；stride 以 float 计。目标格式由选项类型判别（ADR-021）。</summary>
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

    /// <summary>编码 RGBA float 为 EXR；stride 以 float 计。目标格式由选项类型判别（ADR-021）。</summary>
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

    /// <summary>浮点编码上界；格式须为 TIFF 或 EXR，其它返回 0。非法尺寸抛 <see cref="ArgumentOutOfRangeException"/>。</summary>
    public static int GetMaxEncodedSizeFloat(int width, int height, ImageFormat format)
    {
        // TP10/D4：浮点上界同样收敛到默认上限口径。
        if (!ImageSizeLimits.IsValid(width, height))
        {
            throw new ArgumentOutOfRangeException(nameof(width), $"尺寸 {width}x{height} 超出浮点编码上界允许的范围。");
        }

        return format switch
        {
            ImageFormat.Tiff => TiffCodec.GetMaxEncodedSizeFloat(width, height),
            ImageFormat.Exr => ExrCodec.GetMaxEncodedSize(width, height),
            _ => 0,
        };
    }
}
