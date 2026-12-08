using ImgCs.Codecs.Jpeg;
using ImgCs.Codecs.Png;
using ImgCs.Codecs.Webp;
using ImgCs.Core;
using ImgCs.Core.Capabilities;
using ImgCs.Core.Pixels;
using ImgCs.Primitives.Memory;
using ImgCs.Primitives.Pixels;

namespace ImgCs;

/// <summary>
/// 解码后处理（ADR-022 决策 2）：布局转换、EXIF 方向重排、区域裁剪。
/// 只在门面实现一次，入口分部与格式项目内不得再现同类逻辑。
/// </summary>
internal static class FacadePost
{
    /// <summary>
    /// 把 RGBA8 源转换到目标布局并写入目标缓冲。Rgba32 走整行拷贝，
    /// 其它布局由 <see cref="PixelOps"/> 的对应转换承担。容量按目标 bpp 校验。
    /// </summary>
    public static bool ConvertLayout(
        ReadOnlySpan<byte> rgba,
        ImageInfo info,
        Span<byte> destination,
        int destinationStride,
        PixelFormat format,
        out DecodeError error)
    {
        var bpp = PixelFormatInfo.BytesPerPixel(format);
        if (bpp == 0)
        {
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        if (!DestinationGuard.Ensure(destination, destinationStride, info.Width, info.Height, bpp, out error))
        {
            return false;
        }

        var sourceStride = info.Width * 4;
        if (format == PixelFormat.Rgba32)
        {
            CopyRows(rgba, sourceStride, destination, destinationStride, sourceStride, info.Height);
            error = DecodeError.None;
            return true;
        }

        switch (format)
        {
            case PixelFormat.Bgra32:
                PixelOps.RgbaToBgra(rgba, sourceStride, destination, destinationStride, info.Width, info.Height);
                break;
            case PixelFormat.Rgb24:
                PixelOps.RgbaToRgb(rgba, sourceStride, destination, destinationStride, info.Width, info.Height);
                break;
            case PixelFormat.Bgr24:
                PixelOps.RgbaToBgr(rgba, sourceStride, destination, destinationStride, info.Width, info.Height);
                break;
            case PixelFormat.Gray8:
                PixelOps.RgbaToGray(rgba, sourceStride, destination, destinationStride, info.Width, info.Height);
                break;
            case PixelFormat.Rgba64:
                PixelOps.RgbaToRgba64(rgba, sourceStride, destination, destinationStride, info.Width, info.Height);
                break;
            case PixelFormat.Rgb48:
                PixelOps.RgbaToRgb48(rgba, sourceStride, destination, destinationStride, info.Width, info.Height);
                break;
            case PixelFormat.Gray16:
                PixelOps.RgbaToGray16(rgba, sourceStride, destination, destinationStride, info.Width, info.Height);
                break;
            default:
                // 防御次版本新增枚举值（ADR-027 允许新增 PixelFormat 走次版本）：
                // bpp 已登记但此处漏写分支时，不得「什么都没写却返回成功」。
                // 当前不可达，因为 PixelFormatInfo.BytesPerPixel 对未定义值返回 0，入口先拦截。
                error = DecodeError.UnsupportedFeature;
                return false;
        }

        error = DecodeError.None;
        return true;
    }

    /// <summary>按目标布局新分配缓冲并转换。目标按精确尺寸分配，转换失败只可能是布局不受支持。</summary>
    public static byte[] ConvertAllocate(ReadOnlySpan<byte> rgba, ImageInfo info, PixelFormat format)
    {
        var bpp = PixelFormatInfo.BytesPerPixel(format);
        // ConvertLayout 写满目标（全写不变量由 DecodeOverwriteTests 锁定），免去零初始化。
        var target = GC.AllocateUninitializedArray<byte>((int)((long)info.Width * info.Height * bpp));
        if (!ConvertLayout(rgba, info, target, info.Width * bpp, format, out var error))
        {
            // 缓冲由本方法按精确尺寸分配；失败只可能是布局不受支持，属调用方不变量破坏（§12）。
            throw new InvalidOperationException($"ConvertAllocate 收到不受支持的布局 {format}（{error}）。");
        }

        return target;
    }

    /// <summary>
    /// 读取方向值（B-3）：<see cref="DecodeCapability.Orientation"/> 是总开关，
    /// 只有声明该能力的格式才解析方向；具体读取按格式分派（JPEG APP1、PNG eXIf、WebP EXIF，ADR-035）。
    /// 三个读取器都只扫目标块，不触发 ICC 解压。
    /// </summary>
    internal static int ReadOrientation(ImageFormat format, ReadOnlySpan<byte> data)
    {
        if (!CodecCapabilityTable.SupportsDecode(format, DecodeCapability.Orientation)) return 1;
        return format switch
        {
            ImageFormat.Jpeg => JpegMetadata.ReadOrientation(data),
            ImageFormat.Png => PngMetadata.ReadOrientation(data),
            ImageFormat.Webp => WebpMetadata.ReadOrientation(data),
            _ => 1,
        };
    }

    /// <summary>
    /// 按 EXIF Orientation 重排整幅 RGBA8 像素并同步宽高（5..8 互换）。
    /// 能力位未声明方向时不做任何事；TIFF 的 Orientation 2..8 在解析阶段即被拒绝（format-scope 2.1）。
    /// 元数据损坏或方向为 1 时不做任何事。
    /// </summary>
    public static void ApplyOrientation(ref byte[] pixels, ref ImageInfo info, ReadOnlySpan<byte> data)
    {
        var orientation = ReadOrientation(info.Format, data);
        if (orientation is < 2 or > 8) return;

        var swaps = OrientationTransform.SwapsAxes(orientation);
        var width = info.Width;
        var height = info.Height;
        var destinationWidth = swaps ? height : width;
        var destinationHeight = swaps ? width : height;

        // OrientationTransform.Apply 写满目标（见 DecodeOverwriteTests），免去零初始化。
        var rotated = GC.AllocateUninitializedArray<byte>((int)((long)destinationWidth * destinationHeight * 4));
        OrientationTransform.Apply(pixels, width * 4, rotated, destinationWidth * 4, width, height, 4, orientation);

        pixels = rotated;
        info = new ImageInfo(info.Format, destinationWidth, destinationHeight, info.BitsPerChannel, info.HasAlpha, info.IsInterlaced,
            info.Orientation, info.HasIccProfile, info.IsGrayscale, info.IsLossless, info.FrameCount);
    }

    /// <summary>
    /// 按 Orientation 重排并直接转到目标布局。中间缓冲走池、返回前归还，不产生 GC 峰值分配。
    /// 只用于 <c>TryDecodeInto</c>：输出写调用方缓冲，中间物无所有权外流。
    /// <c>TryDecode</c> 的返回值路径仍用 <see cref="ApplyOrientation"/>（所有权交给调用方，不能归还池）。
    /// </summary>
    public static bool ApplyOrientationInto(
        ReadOnlySpan<byte> pixels,
        ref ImageInfo info,
        ReadOnlySpan<byte> data,
        Span<byte> destination,
        int destinationStride,
        PixelFormat format,
        out DecodeError error)
    {
        var orientation = ReadOrientation(info.Format, data);
        if (orientation is < 2 or > 8)
        {
            return ConvertLayout(pixels, info, destination, destinationStride, format, out error);
        }

        var swaps = OrientationTransform.SwapsAxes(orientation);
        var destinationWidth = swaps ? info.Height : info.Width;
        var destinationHeight = swaps ? info.Width : info.Height;

        using var scratch = new PooledBuffer(destinationWidth * destinationHeight * 4);
        OrientationTransform.Apply(pixels, info.Width * 4, scratch.View, destinationWidth * 4, info.Width, info.Height, 4, orientation);
        info = new ImageInfo(info.Format, destinationWidth, destinationHeight, info.BitsPerChannel, info.HasAlpha, info.IsInterlaced,
            info.Orientation, info.HasIccProfile, info.IsGrayscale, info.IsLossless, info.FrameCount);
        return ConvertLayout(scratch.View, info, destination, destinationStride, format, out error);
    }

    /// <summary>把整图中的矩形区域按目标 stride 拷贝出去（区域解码的非快路径）。</summary>
    public static void CropRegion(
        ReadOnlySpan<byte> source,
        int sourceStride,
        in PixelRegion region,
        int bytesPerPixel,
        Span<byte> destination,
        int destinationStride)
    {
        var copyBytes = region.Width * bytesPerPixel;
        for (var row = 0; row < region.Height; row++)
        {
            source.Slice((region.Y + row) * sourceStride + region.X * bytesPerPixel, copyBytes)
                .CopyTo(destination.Slice(row * destinationStride, copyBytes));
        }
    }

    private static void CopyRows(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int rowBytes, int height)
    {
        if (sourceStride == destinationStride && source.Length >= (long)rowBytes * height)
        {
            source[..(rowBytes * height)].CopyTo(destination);
            return;
        }

        for (var row = 0; row < height; row++)
        {
            source.Slice(row * sourceStride, rowBytes).CopyTo(destination.Slice(row * destinationStride, rowBytes));
        }
    }
}
