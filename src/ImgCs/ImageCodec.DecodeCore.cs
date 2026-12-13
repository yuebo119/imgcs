// 解码核心分派（ADR-022 决策 1/2）：能力表前置后按格式 switch 到各 codec。
// 拆出独立分部文件：主门面文件受 400 行规模门禁约束。
using ImgCs.Codecs.Bmp;
using ImgCs.Codecs.Exr;
using ImgCs.Codecs.Gif;
using ImgCs.Codecs.Jpeg;
using ImgCs.Codecs.Pbm;
using ImgCs.Codecs.Png;
using ImgCs.Codecs.Qoi;
using ImgCs.Codecs.Tga;
using ImgCs.Codecs.Tiff;
using ImgCs.Codecs.Webp;
using ImgCs.Core;
using ImgCs.Core.Capabilities;

namespace ImgCs;

public static partial class ImageCodec
{
    private static bool TryDecodeCore(ReadOnlySpan<byte> data, Span<byte> destination, int stride, DecodeMode mode, in DecodeOptions options, out DecodeResult result) =>
        TryDecodeCore(data, destination, stride, mode, options, out result, 0, int.MaxValue);

    // TP13-c：布局直写重载——把目标每像素字节数透传到各 codec 的 TryPrepare 分配。
    private static bool TryDecodeCore(ReadOnlySpan<byte> data, Span<byte> destination, int stride, DecodeMode mode, in DecodeOptions options, out DecodeResult result, int rowStart, int rowEnd, int outputBytesPerPixel = 4)
    {
        // 取消（ADR-035，IR-21）：入口先判一次，解码器在行级或块级边界再判。
        if (options.CancellationToken.IsCancellationRequested)
        {
            result = DecodeResult.Failure(DecodeError.Cancelled);
            return false;
        }

        // 空输入没有魔数可判定，按长度不足归类（S-14）：长度不足 Truncated，魔数不符才 InvalidSignature。
        if (data.IsEmpty)
        {
            result = DecodeResult.Failure(DecodeError.Truncated);
            return false;
        }

        var format = FormatDetector.Detect(data);
        if (format == ImageFormat.Unknown)
        {
            result = DecodeResult.Failure(DecodeError.InvalidSignature);
            return false;
        }

        // 能力表前置（ADR-022 决策 1）：不支持的能力在解析前拒绝，零解析成本。
        var required = mode == DecodeMode.InfoOnly ? DecodeCapability.Info : DecodeCapability.Rgba8;
        if (!CodecCapabilityTable.SupportsDecode(format, required))
        {
            result = DecodeResult.Failure(DecodeError.UnsupportedFeature);
            return false;
        }

        var request = new DecodeRequest(data, new PixelDestination(destination, stride), options, mode, rowStart, rowEnd, outputBytesPerPixel);
        switch (format)
        {
            case ImageFormat.Jpeg:
                return JpegCodec.TryDecode(in request, out result);
            case ImageFormat.Png:
                return PngCodec.TryDecode(in request, out result);
            case ImageFormat.Qoi:
                return QoiCodec.TryDecode(in request, out result);
            case ImageFormat.Pbm:
                return PbmCodec.TryDecode(in request, out result);
            case ImageFormat.Bmp:
                return BmpCodec.TryDecode(in request, out result);
            case ImageFormat.Tga:
                return TgaCodec.TryDecode(in request, out result);
            case ImageFormat.Gif:
                return GifCodec.TryDecode(in request, out result);
            case ImageFormat.Tiff:
                return TiffCodec.TryDecode(in request, out result);
            case ImageFormat.Webp:
                return WebpCodec.TryDecode(in request, out result);
            case ImageFormat.Ico:
            case ImageFormat.Cur:
            case ImageFormat.Ani:
                return TryDecodeIcon(in request, format, out result);
            case ImageFormat.Exr:
                // 能力表已拦截非 InfoOnly 的 byte 域请求（EXR 未声明 Rgba8）。
                return ExrCodec.TryDecode(in request, out result);
            default:
                result = DecodeResult.Failure(DecodeError.UnsupportedFeature);
                return false;
        }
    }
}
