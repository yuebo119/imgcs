// TIFF 16 位直出的门面接线（ADR-037）：16 位源请求 Rgba64 / Rgb48 / Gray16 时走 TiffCodec.TryDecodePage16，
// 不经 RGBA8 降位中转；方向重排按目标布局的每像素字节数复用 OrientationTransform。
using ImgCs.Codecs.Tiff;
using ImgCs.Core;
using ImgCs.Primitives.Memory;
using ImgCs.Primitives.Pixels;

namespace ImgCs;

public static partial class ImageCodec
{
    private static bool TryReadTiff16Info(
        ReadOnlySpan<byte> data,
        int pageIndex,
        bool requireSinglePage,
        in DecodeOptions options,
        out ImageInfo sourceInfo,
        out ImageInfo outputInfo,
        out DecodeError error)
    {
        sourceInfo = default;
        outputInfo = default;
        var request = new DecodeRequest(data, default, options, DecodeMode.InfoOnly);
        if (!TiffCodec.TryDecodePage16(in request, pageIndex, requireSinglePage, out var result))
        {
            error = result.Error;
            return false;
        }

        sourceInfo = result.Info;
        outputInfo = ShouldApplyOrientation(data, options) ? ResolveOutputInfo(data, sourceInfo, options) : sourceInfo;
        error = DecodeError.None;
        return true;
    }

    private static bool TryDecodeTiff16PageInto(
        ReadOnlySpan<byte> data,
        int pageIndex,
        bool requireSinglePage,
        Span<byte> destination,
        int destinationStride,
        out ImageInfo info,
        out DecodeError error,
        in DecodeOptions options)
    {
        info = default;
        if (!TryReadTiff16Info(data, pageIndex, requireSinglePage, options, out var sourceInfo, out var outputInfo, out error)) return false;
        var bpp = GetBytesPerPixel(options.PixelFormat);
        if (bpp == 0)
        {
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        if (!DestinationGuard.Ensure(destination, destinationStride, outputInfo.Width, outputInfo.Height, bpp, out error)) return false;

        var rotates = ShouldApplyOrientation(data, options) && sourceInfo.Orientation is >= 2 and <= 8;
        if (!rotates)
        {
            var request = new DecodeRequest(data, new PixelDestination(destination, destinationStride), options, DecodeMode.DecodeInto);
            if (!TiffCodec.TryDecodePage16(in request, pageIndex, requireSinglePage, out var result))
            {
                error = result.Error;
                return false;
            }

            info = sourceInfo;
            error = DecodeError.None;
            return true;
        }

        var sourceBytes = (long)sourceInfo.Width * sourceInfo.Height * bpp;
        if (sourceBytes > int.MaxValue)
        {
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        using var scratch = new PooledBuffer((int)sourceBytes);
        var sourceRequest = new DecodeRequest(
            data,
            new PixelDestination(scratch.View, sourceInfo.Width * bpp),
            options,
            DecodeMode.DecodeInto);
        if (!TiffCodec.TryDecodePage16(in sourceRequest, pageIndex, requireSinglePage, out var sourceResult))
        {
            error = sourceResult.Error;
            return false;
        }

        OrientationTransform.Apply(
            scratch.View,
            sourceInfo.Width * bpp,
            destination,
            destinationStride,
            sourceInfo.Width,
            sourceInfo.Height,
            bpp,
            sourceInfo.Orientation);
        info = outputInfo;
        error = DecodeError.None;
        return true;
    }

    private static bool TryDecodeTiff16PageAllocated(
        ReadOnlySpan<byte> data,
        int pageIndex,
        bool requireSinglePage,
        out byte[] rgba,
        out ImageInfo info,
        out DecodeError error,
        in DecodeOptions options)
    {
        rgba = [];
        info = default;
        if (!TryReadTiff16Info(data, pageIndex, requireSinglePage, options, out _, out var outputInfo, out error)) return false;

        var bpp = GetBytesPerPixel(options.PixelFormat);
        if (bpp == 0)
        {
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        var length = (long)outputInfo.Width * outputInfo.Height * bpp;
        if (length > int.MaxValue)
        {
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        var target = GC.AllocateUninitializedArray<byte>((int)length);
        if (!TryDecodeTiff16PageInto(data, pageIndex, requireSinglePage, target, outputInfo.Width * bpp, out info, out error, options)) return false;

        rgba = target;
        return true;
    }

    private static bool TryDecodeTiff16Allocate(
        ReadOnlySpan<byte> data,
        out byte[] rgba,
        out ImageInfo info,
        out DecodeError error,
        in DecodeOptions options) =>
        TryDecodeTiff16PageAllocated(data, 0, requireSinglePage: true, out rgba, out info, out error, options);

    private static bool TryDecodeTiff16Into(
        ReadOnlySpan<byte> data,
        Span<byte> destination,
        int destinationStride,
        out ImageInfo info,
        out DecodeError error,
        in DecodeOptions options) =>
        TryDecodeTiff16PageInto(data, 0, requireSinglePage: true, destination, destinationStride, out info, out error, options);
}
