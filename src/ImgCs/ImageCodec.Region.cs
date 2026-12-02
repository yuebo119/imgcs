using ImgCs.Codecs.Jpeg;
using ImgCs.Core;
using ImgCs.Primitives.Pixels;

namespace ImgCs;

public static partial class ImageCodec
{
    /// <summary>
    /// 解码后按 <paramref name="region"/> 输出子区域，布局由 <see cref="DecodeOptions.PixelFormat"/> 决定。
    /// <para>
    /// 策略按格式分级（ADR-018）：
    /// PNG 走按需行窗口（反滤波仍须到目标末行，但窗口外的展开与写出跳过）；
    /// 其余格式为整图解码后裁剪——顺序格式无法跳行，直写格式本身已接近 memcpy。
    /// </para>
    /// </summary>
    public static bool TryDecodeRegion(
        ReadOnlySpan<byte> data,
        in PixelRegion region,
        Span<byte> destination,
        int destinationStride,
        out ImageInfo info,
        out DecodeError error,
        in DecodeOptions options = default)
    {
        info = default;
        if (region.X < 0 || region.Y < 0 || region.Width <= 0 || region.Height <= 0)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        var bytesPerPixel = GetBytesPerPixel(options.PixelFormat);
        if (bytesPerPixel == 0)
        {
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        var required = (long)destinationStride * (region.Height - 1) + (long)region.Width * bytesPerPixel;
        if (destinationStride < region.Width * bytesPerPixel || destination.Length < required)
        {
            error = DecodeError.DestinationTooSmall;
            return false;
        }

        // 先读头信息；region 坐标按输出坐标系解释（ApplyOrientation 生效时宽高可能互换）。
        if (!TryReadInfo(data, out var sourceInfo, out error, options)) return false;
        var outputInfo = ResolveOutputInfo(data, sourceInfo, options);
        if ((long)region.X + region.Width > outputInfo.Width ||
            (long)region.Y + region.Height > outputInfo.Height)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        // PNG 整列区域 + 8 位 RGBA 直写：真按需路径。
        // 需要整宽（region.X == 0 且宽度等于源宽），因为 ExpandRow 按源行偏移写出。
        var canUseRowWindow = sourceInfo.Format == ImageFormat.Png &&
                              options.PixelFormat == PixelFormat.Rgba32 &&
                              !options.ApplyOrientation &&
                              region.X == 0 &&
                              region.Width == sourceInfo.Width;

        if (canUseRowWindow)
        {
            if (!TryDecodeCore(data, destination, destinationStride, DecodeMode.DecodeInto, options, out var result, region.Y, region.Y + region.Height))
            {
                error = result.Error;
                return false;
            }

            info = outputInfo;
            error = DecodeError.None;
            return true;
        }

        // 其余情形：整图解码后裁剪。
        if (!TryDecode(data, out var full, out var fullInfo, out error, options)) return false;
        info = fullInfo;

        var sourceStride = fullInfo.Width * bytesPerPixel;
        var copyBytes = region.Width * bytesPerPixel;
        for (var row = 0; row < region.Height; row++)
        {
            full.AsSpan((region.Y + row) * sourceStride + region.X * bytesPerPixel, copyBytes)
                .CopyTo(destination.Slice(row * destinationStride, copyBytes));
        }

        error = DecodeError.None;
        return true;
    }

    /// <summary>
    /// 输出坐标系下的头信息。ApplyOrientation 只对 JPEG 生效（TIFF 的 Orientation 2..8 在解析阶段
    /// 即被拒绝），Orientation 5..8 时宽高互换。region 坐标按该坐标系解释。
    /// </summary>
    private static ImageInfo ResolveOutputInfo(ReadOnlySpan<byte> data, ImageInfo sourceInfo, in DecodeOptions options)
    {
        if (!options.ApplyOrientation || sourceInfo.Format != ImageFormat.Jpeg) return sourceInfo;

        var orientation = JpegMetadata.ReadOrientation(data);
        if (orientation is < 2 or > 8 || !OrientationTransform.SwapsAxes(orientation)) return sourceInfo;

        return new ImageInfo(
            sourceInfo.Format,
            sourceInfo.Height,
            sourceInfo.Width,
            sourceInfo.BitsPerChannel,
            sourceInfo.HasAlpha,
            sourceInfo.IsInterlaced);
    }
}
