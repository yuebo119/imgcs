// 动画信息查询（ADR-032）：只读容器头与循环次数，不解码像素。
using ImgCs.Codecs.Gif;
using ImgCs.Codecs.Png;
using ImgCs.Codecs.Webp;

namespace ImgCs;

public static partial class ImageCodec
{
    /// <summary>
    /// 读取动画信息（ADR-032）：帧数、画布尺寸与循环次数，不解码像素。
    /// 支持 GIF、APNG 与动画 WebP；静态图返回 <see cref="AnimationInfo.FrameCount"/> = 1、
    /// <see cref="AnimationInfo.LoopCount"/> = 0。格式无法识别返回 <see cref="DecodeError.InvalidSignature"/>。
    /// </summary>
    public static bool TryReadAnimationInfo(
        ReadOnlySpan<byte> data,
        out AnimationInfo info,
        out DecodeError error,
        in DecodeOptions options = default)
    {
        info = default;
        error = DecodeError.None;

        if (!options.IsInputLengthValid(data.Length))
        {
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        if (data.IsEmpty)
        {
            error = DecodeError.Truncated;
            return false;
        }

        var format = FormatDetector.Detect(data);
        if (format == ImageFormat.Unknown)
        {
            error = DecodeError.InvalidSignature;
            return false;
        }

        switch (format)
        {
            case ImageFormat.Gif:
                return GifFrameReader.TryReadAnimationInfo(data, out info, out error);

            case ImageFormat.Png:
                return PngFrameReader.TryReadAnimationInfo(data, out info, out error);

            case ImageFormat.Webp:
                if (WebpFrameReader.TryReadAnimationInfo(data, out info, out error)) return true;
                if (error != DecodeError.UnsupportedFeature) return false;
                break;
        }

        // 其它格式与静态 WebP：查询类入口按单帧降级（ADR-024）。
        if (!TryReadInfo(data, out var imageInfo, out error, options)) return false;
        info = new AnimationInfo(imageInfo.Format, imageInfo.Width, imageInfo.Height, frameCount: 1, loopCount: 0);
        return true;
    }
}
