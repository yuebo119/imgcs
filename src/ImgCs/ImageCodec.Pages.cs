// 多页读取（ADR-019）：页数读取与按页解码。去格式名，由 Pages 能力位判定（ADR-022）。
using ImgCs.Codecs.Tiff;
using ImgCs.Core;
using ImgCs.Core.Capabilities;

namespace ImgCs;

public static partial class ImageCodec
{
    /// <summary>
    /// 读取页数（ADR-019）。不声明 <see cref="DecodeCapability.Pages"/> 的格式返回
    /// <see cref="DecodeError.UnsupportedFeature"/>。
    /// </summary>
    /// <remarks>
    /// 不收 <see cref="DecodeOptions"/>：本方法只沿 IFD 链计数，不分配像素缓冲，
    /// 尺寸/像素上限、输出布局与转正开关都不影响结果。
    /// </remarks>
    public static bool TryReadPageCount(
        ReadOnlySpan<byte> data,
        out int pageCount,
        out DecodeError error)
    {
        pageCount = 0;
        error = DecodeError.None;

        if (!TryResolvePageFormat(data, out error)) return false;

        if (!TiffParser.TryParsePage(data, 0, requireSinglePage: false, out _, out error)) return false;

        // 从页 0 起沿 next IFD 链计数。逐页解析失败即以已数到的页数为准。
        pageCount = 1;
        while (pageCount < int.MaxValue)
        {
            if (!TiffParser.TryParsePage(data, pageCount, requireSinglePage: false, out _, out _)) break;
            pageCount++;
        }

        return pageCount > 0;
    }

    /// <summary>
    /// 解码指定页（ADR-019）。页索引越界返回 <see cref="DecodeError.InvalidData"/>。
    /// 单页入口 <see cref="TryDecode"/> 仍只解第 0 页且遇到多页返回不支持。
    /// </summary>
    public static bool TryDecodePage(
        ReadOnlySpan<byte> data,
        int pageIndex,
        Span<byte> destination,
        int destinationStride,
        out ImageInfo info,
        out DecodeError error,
        in DecodeOptions options = default)
    {
        info = default;
        error = DecodeError.None;

        if (pageIndex < 0)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        if (!TryResolvePageFormat(data, out error)) return false;

        if (options.PixelFormat != PixelFormat.Rgba32)
        {
            // 多页入口只支持 RGBA8 直写；其它布局先解到独立缓冲再转换。
            // TIFF 的 Orientation 2..8 在解析阶段即被拒绝（format-scope 2.1），ApplyOrientation 对本入口无作用。
            if (!TryDecodePageAllocated(data, pageIndex, out var pixels, out info, out error, options)) return false;
            var bpp = GetBytesPerPixel(options.PixelFormat);
            if (bpp == 0)
            {
                error = DecodeError.UnsupportedFeature;
                return false;
            }

            if (!DestinationGuard.Ensure(destination, destinationStride, info.Width, info.Height, bpp, out error))
            {
                return false;
            }

            return FacadePost.ConvertLayout(pixels, info, destination, destinationStride, options.PixelFormat, out error);
        }

        var request = new DecodeRequest(
            data, new PixelDestination(destination, destinationStride), options, DecodeMode.DecodeInto);
        if (!TiffCodec.TryDecodePage(in request, pageIndex, requireSinglePage: false, out var result))
        {
            error = result.Error;
            return false;
        }

        info = result.Info;
        return true;
    }

    /// <summary>页能力判定：Unknown 返回 InvalidSignature，未声明 Pages 返回 UnsupportedFeature。</summary>
    private static bool TryResolvePageFormat(ReadOnlySpan<byte> data, out DecodeError error)
    {
        var format = FormatDetector.Detect(data);
        if (format == ImageFormat.Unknown)
        {
            error = DecodeError.InvalidSignature;
            return false;
        }

        if (!CodecCapabilityTable.SupportsDecode(format, DecodeCapability.Pages))
        {
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        error = DecodeError.None;
        return true;
    }

    private static bool TryDecodePageAllocated(
        ReadOnlySpan<byte> data,
        int pageIndex,
        out byte[] pixels,
        out ImageInfo info,
        out DecodeError error,
        in DecodeOptions options)
    {
        pixels = [];
        info = default;
        var request = new DecodeRequest(data, default, options, DecodeMode.DecodeAllocate);
        if (!TiffCodec.TryDecodePage(in request, pageIndex, requireSinglePage: false, out var result) || result.AllocatedRgba is null)
        {
            error = result.Error;
            return false;
        }

        pixels = result.AllocatedRgba;
        info = result.Info;
        error = DecodeError.None;
        return true;
    }
}
