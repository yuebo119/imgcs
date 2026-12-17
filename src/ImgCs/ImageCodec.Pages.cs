// 多页读取（ADR-019）：页数读取与按页解码。去格式名，由 Pages 能力位判定（ADR-022）。
using ImgCs.Codecs.Tiff;
using ImgCs.Core;
using ImgCs.Core.Capabilities;
using ImgCs.Primitives.Pixels;

namespace ImgCs;

public static partial class ImageCodec
{
    /// <summary>
    /// 读取页数（ADR-019）。不声明 <see cref="DecodeCapability.Pages"/> 的已知格式按单页返回 1：
    /// 查询类入口对「格式没有多页概念」统一降级为成功，与 <see cref="TryEnumerateFrames"/> 和
    /// <see cref="TryReadMetadata"/> 的语义一致（ADR-024）。格式无法识别仍返回
    /// <see cref="DecodeError.InvalidSignature"/>。
    /// </summary>
    /// <remarks>
    /// 只沿 IFD 链计数，不分配像素缓冲，输出布局与转正开关不影响结果；但约束类选项照常生效：
    /// <see cref="DecodeOptions.MaxInputBytes"/> 超限返回 <see cref="DecodeError.DimensionTooLarge"/>
    /// （ADR-027 选项三层规则，约束类对所有入口一致）。
    /// </remarks>
    public static bool TryReadPageCount(
        ReadOnlySpan<byte> data,
        out int pageCount,
        out DecodeError error,
        in DecodeOptions options = default)
    {
        pageCount = 0;
        error = DecodeError.None;

        if (!options.IsInputLengthValid(data.Length))
        {
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        var format = FormatDetector.Detect(data);
        if (format == ImageFormat.Unknown)
        {
            error = DecodeError.InvalidSignature;
            return false;
        }

        if (!CodecCapabilityTable.SupportsDecode(format, DecodeCapability.Pages))
        {
            pageCount = 1;
            return true;
        }

        // TP10/T-G19：MaxEdge/MaxPixels 照常生效——链计数不读单页尺寸，此处对首图
        // 计划尺寸预检（其余页尺寸在 TryReadPageInfo/TryDecodePage 按页校验）。
        if (!TiffParser.TryParsePage(data, 0, requireSinglePage: false, out var firstPlan, out error)) return false;
        if (!options.IsValid(firstPlan.Width, firstPlan.Height))
        {
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        // 单遍沿链计数：visited 集合防环（P0-A10），逐页重解析在环状链下无界且 O(n²)。
        if (!TiffParser.TryWalkIfdChain(data, out pageCount, out error)) return false;

        // 审计修复（2026-12-14）：页数为 0 时曾返回 false 但 error 保持 None，违反失败必带错误码。
        if (pageCount <= 0)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        return true;
    }

    /// <summary>
    /// 解码指定页（ADR-019）。页索引越界返回 <see cref="DecodeError.InvalidData"/>。
    /// 单页入口 <see cref="TryDecode"/> 仍只解第 0 页且遇到多页返回不支持；
    /// 需要「取首图」语义用 <see cref="TryDecodeFirstFrame"/>（ADR-036）。
    /// <see cref="DecodeOptions.ApplyOrientation"/> 按页的 Orientation 转正（ADR-036）。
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

        // 16 位源 + 16 位布局：走 TIFF 16 位直出（ADR-037），不先降为 RGBA8 再升位。
        if (PixelFormatInfo.Is16Bit(options.PixelFormat) &&
            TryReadPageInfo(data, pageIndex, out var pageHeader, out _, options) &&
            pageHeader.BitsPerChannel > 8)
        {
            return TryDecodeTiff16PageInto(data, pageIndex, requireSinglePage: false, destination, destinationStride, out info, out error, options);
        }

        // 方向转正（ADR-036）：先按页解出 RGBA8，再按该页 Orientation 重排并转到目标布局。
        if (ShouldApplyOrientation(data, options))
        {
            if (!TryDecodePageAllocated(data, pageIndex, out var orientedPixels, out info, out error, options)) return false;
            return FacadePost.ApplyOrientationInto(orientedPixels, ref info, destination, destinationStride, options.PixelFormat, out error);
        }

        if (options.PixelFormat != PixelFormat.Rgba32)
        {
            // 多页入口只支持 RGBA8 直写；其它布局先解到独立缓冲再转换。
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

    /// <summary>
    /// 读取指定页的头信息而不解码像素（ADR-019）。异尺寸多页 TIFF 的两段式分配依据：
    /// 先逐页 <see cref="TryReadPageInfo"/> 拿到各页尺寸，再按页分配缓冲。
    /// 页索引越界返回 <see cref="DecodeError.InvalidData"/>，未声明 Pages 的格式返回
    /// <see cref="DecodeError.UnsupportedFeature"/>。约束类选项照常生效
    /// （<see cref="DecodeOptions.MaxInputBytes"/>、<see cref="DecodeOptions.MaxEdge"/>、
    /// <see cref="DecodeOptions.MaxPixels"/>），与 <see cref="TryReadInfo"/> 的拒绝口径一致。
    /// </summary>
    public static bool TryReadPageInfo(
        ReadOnlySpan<byte> data,
        int pageIndex,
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

        var request = new DecodeRequest(data, default, options, DecodeMode.InfoOnly);
        if (!TiffCodec.TryDecodePage(in request, pageIndex, requireSinglePage: false, out var result))
        {
            error = result.Error;
            return false;
        }

        info = ResolveOutputInfo(data, result.Info, options);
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
