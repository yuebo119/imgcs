using ImgCs.Codecs.Icon;
using ImgCs.Codecs.Png;
using ImgCs.Core;
using ImgCs.Core.Memory;

namespace ImgCs;

public static partial class ImageCodec
{
    private const int IconContainerOverhead = 22;
    private const int MaxIconEdge = 256;

    /// <summary>
    /// ICO/CUR/ANI 解码编排。容器解析在 Codecs.Icon，PNG 条目由门面调 PngCodec，
    /// DIB 条目交 Codecs.Icon 的独立解码路径（Codecs 之间不得互引，C-11）。
    /// </summary>
    internal static bool TryDecodeIcon(in DecodeRequest request, ImageFormat format, out DecodeResult result)
    {
        var data = request.Input;
        if (format == ImageFormat.Ani)
        {
            if (!AniParser.TryExtractFirstIcon(data, out var embedded, out var aniError))
            {
                result = DecodeResult.Failure(aniError);
                return false;
            }

            data = embedded;
        }

        if (!IconParser.TryParse(data, out var container, out var error))
        {
            result = DecodeResult.Failure(error);
            return false;
        }

        var entry = container.Entry;
        var info = new ImageInfo(format, entry.Width, entry.Height, bitsPerChannel: 8, hasAlpha: true, isInterlaced: false);
        if (!request.TryPrepare(info, out var destination, out var allocated, out error))
        {
            result = DecodeResult.Failure(error);
            return false;
        }

        if (request.Mode == DecodeMode.InfoOnly)
        {
            result = new DecodeResult(info, DecodeError.None, allocated);
            return true;
        }

        var payload = data.Slice(entry.ImageOffset, entry.BytesInRes);
        if (entry.IsPng)
        {
            var pngRequest = new DecodeRequest(payload, destination, request.Options, DecodeMode.DecodeInto);
            if (!PngCodec.TryDecode(in pngRequest, out var pngResult))
            {
                result = DecodeResult.Failure(pngResult.Error);
                return false;
            }

            if (pngResult.Info.Width != entry.Width || pngResult.Info.Height != entry.Height)
            {
                result = DecodeResult.Failure(DecodeError.InvalidData);
                return false;
            }
        }
        else if (!DibEntryDecoder.TryDecode(payload, destination.Pixels, destination.Stride, entry.Width, entry.Height, out error))
        {
            result = DecodeResult.Failure(error);
            return false;
        }

        result = new DecodeResult(info, DecodeError.None, allocated);
        return true;
    }

    private static int GetMaxIconEncodedSize(int width, int height)
    {
        if (width is < 1 or > MaxIconEdge || height is < 1 or > MaxIconEdge)
        {
            return 0;
        }

        return IconContainerOverhead + PngCodec.GetMaxEncodedSize(width, height);
    }

    private static bool TryEncodeIcon(
        ReadOnlySpan<byte> rgba,
        int width,
        int height,
        int sourceStride,
        int hotspotX,
        int hotspotY,
        bool isCursor,
        Span<byte> destination,
        out int bytesWritten,
        out EncodeError error)
    {
        bytesWritten = 0;
        if (width is < 1 or > MaxIconEdge || height is < 1 or > MaxIconEdge)
        {
            error = EncodeError.InvalidArgument;
            return false;
        }

        var bound = PngCodec.GetMaxEncodedSize(width, height);
        var scratch = BufferPool.Rent(bound, out var pngView);
        try
        {
            var pngRequest = new EncodeRequest<PngEncodeOptions>(
                new PixelSource(rgba, width, height, sourceStride),
                pngView,
                PngEncodeOptions.Default);
            if (!PngCodec.TryEncode(in pngRequest, out var pngResult))
            {
                error = pngResult.Error;
                return false;
            }

            return IconEncoder.TryWrite(
                pngView[..pngResult.BytesWrittenOrRequired],
                width,
                height,
                hotspotX,
                hotspotY,
                isCursor,
                destination,
                out bytesWritten,
                out error);
        }
        finally
        {
            BufferPool.Return(scratch);
        }
    }
}
