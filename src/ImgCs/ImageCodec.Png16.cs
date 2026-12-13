// PNG 16 位直出的门面接线（ADR-035，IR-11）：目标布局为 16 位时走 PngCodec.TryDecode16，
// 不经 8 位中转；其余格式仍由 RejectsHighDepthSource 拒绝。
using ImgCs.Codecs.Jpeg;
using ImgCs.Codecs.Png;
using ImgCs.Core;
using ImgCs.Primitives.Pixels;

namespace ImgCs;

public static partial class ImageCodec
{
    private static bool TryDecodeJpegLayoutInto(ReadOnlySpan<byte> data, Span<byte> destination, int destinationStride, out ImageInfo info, out DecodeError error, in DecodeOptions options, int bytesPerPixel)
    {
        var request = new DecodeRequest(data, new PixelDestination(destination, destinationStride), options, DecodeMode.DecodeInto, 0, int.MaxValue, outputBytesPerPixel: bytesPerPixel);
        if (!JpegCodec.TryDecode(in request, out var result))
        {
            info = default;
            error = result.Error;
            return false;
        }

        info = EnrichInfo(result.Info, data, infoOnly: false);
        error = DecodeError.None;
        return true;
    }

    private static bool TryDecodePngGray8Into(ReadOnlySpan<byte> data, Span<byte> destination, int destinationStride, out ImageInfo info, out DecodeError error, in DecodeOptions options)
    {
        var request = new DecodeRequest(data, new PixelDestination(destination, destinationStride), options, DecodeMode.DecodeInto, 0, int.MaxValue);
        if (!PngDecoder.TryDecodeGray8(in request, out var result))
        {
            info = default;
            error = result.Error;
            return false;
        }

        info = EnrichInfo(result.Info, data, infoOnly: false);
        error = DecodeError.None;
        return true;
    }

    private static bool TryDecodePng16Into(ReadOnlySpan<byte> data, Span<byte> destination, int destinationStride, out ImageInfo info, out DecodeError error, in DecodeOptions options)
    {
        var request = new DecodeRequest(data, new PixelDestination(destination, destinationStride), options, DecodeMode.DecodeInto, 0, int.MaxValue);
        if (!PngDecoder.TryDecode16(in request, out var result))
        {
            info = default;
            error = result.Error;
            return false;
        }

        info = EnrichInfo(result.Info, data, infoOnly: false);
        error = DecodeError.None;
        return true;
    }

    private static bool TryDecodePng16Allocate(ReadOnlySpan<byte> data, out byte[] rgba, out ImageInfo info, out DecodeError error, in DecodeOptions options)
    {
        rgba = [];
        if (!TryReadSourceInfo(data, out var header, out error, options))
        {
            info = default;
            return false;
        }

        var bpp = PixelFormatInfo.BytesPerPixel(options.PixelFormat);
        var bytes = (long)header.Width * header.Height * bpp;
        // TP10/P2-G06：PNG16 分配路径补 MaxWorkingSetBytes（与 byte 域同一估算口径）。
        if (options.MaxWorkingSetBytes > 0 && bytes > options.MaxWorkingSetBytes)
        {
            info = default;
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        if (bytes > int.MaxValue)
        {
            info = default;
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        var buffer = GC.AllocateUninitializedArray<byte>((int)bytes);
        if (!TryDecodePng16Into(data, buffer, header.Width * bpp, out info, out error, options)) return false;
        rgba = buffer;
        return true;
    }
}
