using ImgCs.Core;
using ImgCs.Core.Capabilities;
using ImgCs.Primitives.Memory;
using ImgCs.Primitives.Pixels;

namespace ImgCs;

public static partial class ImageCodec
{
    /// <summary>
    /// 解码后按 <paramref name="region"/> 输出子区域，布局由 <see cref="DecodeOptions.PixelFormat"/> 决定。
    /// <para>
    /// 策略按格式分级（ADR-018）：PNG 走按需行窗口（反滤波仍须到目标末行，但窗口外的展开与写出跳过）；
    /// 其余格式为整图解码后裁剪（顺序格式无法跳行，直写格式本身已接近 memcpy）。
    /// 注意：整图路径的峰值内存是整幅 W×H×4，受 <see cref="ImageSizeLimits"/> 全局上限约束；
    /// 请求小区域不会降低该峰值，需要低内存取小区域时应等行窗口能力覆盖到对应格式。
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

        if (!DestinationGuard.Ensure(destination, destinationStride, region.Width, region.Height, bytesPerPixel, out error))
        {
            return false;
        }

        // 先读头信息；region 坐标按输出坐标系解释（ApplyOrientation 生效时宽高可能互换）。
        if (!TryReadSourceInfo(data, out var sourceInfo, out error, options)) return false;
        var outputInfo = ResolveOutputInfo(data, sourceInfo, options);
        if ((long)region.X + region.Width > outputInfo.Width ||
            (long)region.Y + region.Height > outputInfo.Height)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        // PNG 整列区域 + 8 位 RGBA 直写：真按需路径。
        // 需要整宽（region.X == 0 且宽度等于源宽），因为 ExpandRow 按源行偏移写出。
        var canUseRowWindow = CodecCapabilityTable.SupportsDecode(sourceInfo.Format, DecodeCapability.Window) &&
                              options.PixelFormat == PixelFormat.Rgba32 &&
                              !options.ApplyOrientation &&
                              region.X == 0 &&
                              region.Width == outputInfo.Width;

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

        // 全区请求且为 RGBA8 直写：与 TryDecodeInto 等价，直接写目标，省掉整图中转。
        if (options.PixelFormat == PixelFormat.Rgba32 && !options.ApplyOrientation &&
            region.X == 0 && region.Y == 0 && region.Width == outputInfo.Width && region.Height == outputInfo.Height)
        {
            if (!TryDecodeCore(data, destination, destinationStride, DecodeMode.DecodeInto, options, out var directResult))
            {
                error = directResult.Error;
                return false;
            }

            info = directResult.Info;
            error = DecodeError.None;
            return true;
        }

        // 整图 RGBA 且无需转正：解码到池缓冲后裁剪，避免每次区域请求分配整幅 GC 缓冲。
        // 全写不变量由 DecodeOverwriteTests 锁定，池缓冲的旧内容不会泄漏到输出。
        if (options.PixelFormat == PixelFormat.Rgba32 && !options.ApplyOrientation)
        {
            var fullLength = (long)sourceInfo.Width * sourceInfo.Height * 4;
            if (fullLength > int.MaxValue)
            {
                error = DecodeError.DimensionTooLarge;
                return false;
            }

            using var fullOwner = new PooledBuffer((int)fullLength);
            if (!TryDecodeCore(data, fullOwner.View, sourceInfo.Width * 4, DecodeMode.DecodeInto, options, out var pooledResult))
            {
                error = pooledResult.Error;
                return false;
            }

            info = pooledResult.Info;
            FacadePost.CropRegion(fullOwner.View, info.Width * 4, region, bytesPerPixel, destination, destinationStride);
            error = DecodeError.None;
            return true;
        }

        // 非 Rgba32 或需转正：整图解码到独立缓冲后裁剪。
        if (!TryDecode(data, out var full, out var fullInfo, out error, options)) return false;
        info = fullInfo;

        FacadePost.CropRegion(full, fullInfo.Width * bytesPerPixel, region, bytesPerPixel, destination, destinationStride);
        error = DecodeError.None;
        return true;
    }

    /// <summary>
    /// 输出坐标系下的头信息。ScaleDenom 已由各 codec 的 InfoOnly 分支应用（JpegCodec 返回缩放尺寸），
    /// 这里只处理 ApplyOrientation：只对 JPEG 生效（TIFF 的 Orientation 2..8 在解析阶段即被拒绝），
    /// Orientation 5..8 时宽高互换。region 坐标按该坐标系解释。
    /// </summary>
    private static ImageInfo ResolveOutputInfo(ReadOnlySpan<byte> data, ImageInfo sourceInfo, in DecodeOptions options)
    {
        var info = sourceInfo;
        if (!options.ApplyOrientation) return info;

        // 能力位是总开关（B-3）：未声明 Orientation 的格式忽略该选项。
        // TP13-b：方向已在 codec 构造点自填，直接取 info.Orientation，不再重扫。
        var orientation = info.Orientation;
        if (orientation is < 2 or > 8 || !OrientationTransform.SwapsAxes(orientation)) return info;

        return new ImageInfo(
            info.Format,
            info.Height,
            info.Width,
            info.BitsPerChannel,
            info.HasAlpha,
            info.IsInterlaced,
            info.Orientation,
            info.HasIccProfile,
            info.IsGrayscale,
            info.IsLossless,
            info.FrameCount);
    }
}
