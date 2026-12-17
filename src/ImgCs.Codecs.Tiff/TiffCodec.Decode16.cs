// TIFF 16 位直出条目（ADR-037）：输出布局为 Rgba64 / Rgb48 / Gray16 时走 TiffDecoder.TryDecode16。
using System.Buffers;
using ImgCs.Core;
using ImgCs.Primitives.Pixels;

namespace ImgCs.Codecs.Tiff;

internal static partial class TiffCodec
{
    public static bool TryDecode16(in DecodeRequest request, out DecodeResult result) =>
        TryDecodePage16(in request, pageIndex: 0, requireSinglePage: request.Mode != DecodeMode.InfoOnly, out result);

    public static bool TryDecodePage16(in DecodeRequest request, int pageIndex, bool requireSinglePage, out DecodeResult result)
    {
        if (!TiffParser.TryParsePage(request.Input, pageIndex, requireSinglePage, out var file, out var error))
        {
            result = DecodeResult.Failure(error);
            return false;
        }

        var info = new ImageInfo(ImageFormat.Tiff, file.Width, file.Height, (byte)file.BitsPerSample, file.HasAlpha, isInterlaced: false,
            orientation: (byte)TiffMetadata.ReadOrientation(request.Input, pageIndex), hasIccProfile: TiffMetadata.HasIccProfile(request.Input, pageIndex), isGrayscale: false, isLossless: true, frameCount: 1);

        var format = request.Options.PixelFormat;
        var bpp = format.GetBytesPerPixel();
        if (!PixelFormatInfo.Is16Bit(format) || bpp == 0 || file.BitsPerSample != 16 || file.IsFloat)
        {
            result = DecodeResult.Failure(DecodeError.UnsupportedFeature);
            return false;
        }

        if (!request.Options.IsInputLengthValid(request.Input.Length) || !request.Options.IsValid(info.Width, info.Height))
        {
            result = DecodeResult.Failure(DecodeError.DimensionTooLarge);
            return false;
        }

        var outputBytes = (long)info.Width * info.Height * bpp;
        if (outputBytes > int.MaxValue ||
            (request.Options.MaxWorkingSetBytes > 0 && outputBytes > request.Options.MaxWorkingSetBytes))
        {
            result = DecodeResult.Failure(DecodeError.DimensionTooLarge);
            return false;
        }

        if (request.Mode == DecodeMode.InfoOnly)
        {
            result = new DecodeResult(info, DecodeError.None, null);
            return true;
        }

        if (request.Options.CancellationToken.IsCancellationRequested)
        {
            result = DecodeResult.Failure(DecodeError.Cancelled);
            return false;
        }

        if (!DestinationGuard.Ensure(request.Destination.Pixels, request.Destination.Stride, info.Width, info.Height, bpp, out error))
        {
            result = DecodeResult.Failure(error);
            return false;
        }

        var decoded = TiffDecoder.TryDecode16(file, request.Input, request.Destination.Pixels, request.Destination.Stride,
            format, request.Options.CancellationToken, out error);
        result = decoded ? new DecodeResult(info, DecodeError.None, null) : DecodeResult.Failure(error);
        return decoded;
    }
}
