using ImgCs.Core;

namespace ImgCs.Codecs.Exr;

internal static class ExrCodec
{
    /// <summary>
    /// EXR 解码入口：读头与浮点解码共用（ADR-022 决策 2）。
    /// 通用 RGBA8 域返回不支持；能力表已拦截非 InfoOnly 的 byte 域请求。
    /// </summary>
    public static bool TryDecode(in DecodeRequest request, out DecodeResult result)
    {
        if (!ExrParser.TryParse(request.Input, out var header, out var error))
        {
            result = DecodeResult.Failure(error);
            return false;
        }

        var info = InfoFor(in header);

        if (request.Mode == DecodeMode.InfoOnly)
        {
            // 读头与输出域无关，用 byte 域的 Prepare 只做输入与尺寸上限校验。
            if (!request.TryPrepare(info, out _, out _, out var infoError))
            {
                result = DecodeResult.Failure(infoError);
                return false;
            }

            result = new DecodeResult(info, DecodeError.None, null);
            return true;
        }

        if (request.Domain != OutputDomain.Float32)
        {
            result = DecodeResult.Failure(DecodeError.UnsupportedFeature);
            return false;
        }

        if (!request.TryPrepareFloat(info, out var destination, out var strideFloats, out var allocatedFloats, out var prepareError))
        {
            result = DecodeResult.Failure(prepareError);
            return false;
        }

        if (!ExrDecoder.TryDecode(request.Input, header, destination, strideFloats, out error))
        {
            result = DecodeResult.Failure(error);
            return false;
        }

        result = new DecodeResult(info, DecodeError.None, null, allocatedFloats);
        return true;
    }

    public static bool TryEncode(
        ReadOnlySpan<float> rgba,
        int width,
        int height,
        int stride,
        ExrPixelType pixelType,
        ExrCompression compression,
        Span<byte> destination,
        out int bytesWritten,
        out EncodeError error)
        => ExrEncoder.TryEncode(rgba, width, height, stride, pixelType, compression, destination, out bytesWritten, out error);

    public static int GetMaxEncodedSize(int width, int height) => ExrEncoder.GetMaxEncodedSize(width, height);

    private static ImageInfo InfoFor(in ExrHeader header) =>
        new(ImageFormat.Exr, header.Width, header.Height, (byte)header.BitsPerChannel, header.HasAlpha, isInterlaced: false,
            orientation: 1, hasIccProfile: false, isGrayscale: false, isLossless: true, frameCount: 1);
}
