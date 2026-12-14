// 动画帧枚举（ADR-019）：GIF、动画 WebP、APNG。静态图返回单帧。
// 每帧输出已合成到画布的完整 RGBA8，调用方不需要处理 disposal / blend。
using ImgCs.Codecs.Gif;
using ImgCs.Codecs.Png;
using ImgCs.Codecs.Webp;

namespace ImgCs;

public static partial class ImageCodec
{
    /// <summary>
    /// 枚举动画帧（ADR-019）。支持 GIF、动画 WebP（ANMF）、APNG；静态图返回单帧。
    /// </summary>
    /// <remarks>
    /// 每帧是整画布大小的已合成 RGBA8 图，内存开销为「帧数 × 画布」。
    /// 参数收 <see cref="ICollection{T}"/> 而非返回数组，调用方可传自定义集合做流式消费
    /// （只保留当前帧）。输入收 <see cref="ReadOnlySpan{T}"/>：帧像素是新分配的，
    /// 不需要 <see cref="ReadOnlyMemory{T}"/> 的所有权语义（ADR-027 形态收口 B-4）。
    /// </remarks>
    public static bool TryEnumerateFrames(
        ReadOnlySpan<byte> data,
        ICollection<AnimationFrame> frames,
        out ImageInfo canvasInfo,
        out DecodeError error,
        in DecodeOptions options = default)
    {
        canvasInfo = default;
        error = DecodeError.None;

        // 参数错误与输入错误分开：null 集合是调用方编程错误，不属于可恢复的 DecodeError 域。
        ArgumentNullException.ThrowIfNull(frames);

        if (!options.IsInputLengthValid(data.Length))
        {
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        var format = FormatDetector.Detect(data);
        switch (format)
        {
            case ImageFormat.Gif:
                return GifFrameReader.TryEnumerate(data, frames, out canvasInfo, out error, options);

            case ImageFormat.Webp:
                if (WebpFrameReader.TryEnumerate(data, frames, out canvasInfo, out error, options)) return true;
                if (error != DecodeError.UnsupportedFeature) return false;
                // 静态 WebP：退回单帧。
                return EnumerateSingleFrame(data, frames, out canvasInfo, out error, options);

            case ImageFormat.Png:
                if (PngFrameReader.TryEnumerate(data, frames, out canvasInfo, out error, options)) return true;
                if (error != DecodeError.UnsupportedFeature) return false;
                // 静态 PNG：退回单帧。
                return EnumerateSingleFrame(data, frames, out canvasInfo, out error, options);

            default:
                // 其它格式不支持动画；按单帧处理（保持「静态图返回单帧」的语义）。
                return EnumerateSingleFrame(data, frames, out canvasInfo, out error, options);
        }
    }

    /// <summary>把静态图作为单帧动画返回。</summary>
    private static bool EnumerateSingleFrame(
        ReadOnlySpan<byte> data,
        ICollection<AnimationFrame> frames,
        out ImageInfo canvasInfo,
        out DecodeError error,
        in DecodeOptions options)
    {
        canvasInfo = default;
        // 审计修复（2026-12-14）：AnimationFrame 契约是整画布 RGBA8，非默认布局曾原样透传，
        // 产生长度不符的帧。非 Rgba32 输出显式拒绝，不静默改写调用方选项。
        if (options.PixelFormat != PixelFormat.Rgba32)
        {
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        if (!TryDecode(data, out var pixels, out canvasInfo, out error, options)) return false;

        frames.Add(new AnimationFrame(pixels, 0, 0, 0, canvasInfo.Width, canvasInfo.Height));
        return true;
    }
}
