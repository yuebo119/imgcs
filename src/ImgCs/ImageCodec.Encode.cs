using ImgCs.Codecs.Bmp;
using ImgCs.Codecs.Gif;
using ImgCs.Codecs.Jpeg;
using ImgCs.Codecs.Pbm;
using ImgCs.Codecs.Png;
using ImgCs.Codecs.Qoi;
using ImgCs.Codecs.Tga;
using ImgCs.Codecs.Tiff;
using ImgCs.Codecs.Webp;
using ImgCs.Core;

namespace ImgCs;

public static partial class ImageCodec
{
    /// <summary>
    /// 编码 JPEG 到调用方缓冲；容量不足时回填所需字节数（FR-E-04）。
    /// <paramref name="sourceFormat"/> 只接受 Rgba32（直通）与 Bgra32（入口转一次），其余返回 InvalidArgument（ADR-027）。
    /// </summary>
    public static bool TryEncodeJpeg(ReadOnlySpan<byte> rgba, int width, int height, int sourceStride, in JpegEncodeOptions options, Span<byte> destination, out int bytesWritten, out EncodeError error, PixelFormat sourceFormat = PixelFormat.Rgba32)
    {
        using var source = NormalizeSource(rgba, width, height, sourceStride, sourceFormat);
        if (!source.Ok) return FailSourceLayout(out bytesWritten, out error);

        var request = new EncodeRequest<JpegEncodeOptions>(new PixelSource(source.Pixels, width, height, source.Stride, source.SourceFormat), destination, options);
        if (!JpegCodec.TryEncode(in request, out var result)) return FailEncode(result, out bytesWritten, out error);
        return CompleteEncode(result, out bytesWritten, out error);
    }

    /// <summary>编码 PNG 到调用方缓冲；容量不足时回填所需字节数（FR-E-04）。源布局契约同 <see cref="TryEncodeJpeg"/>，另接受 16 位源（ADR-035，IR-11）。</summary>
    public static bool TryEncodePng(ReadOnlySpan<byte> rgba, int width, int height, int sourceStride, in PngEncodeOptions options, Span<byte> destination, out int bytesWritten, out EncodeError error, PixelFormat sourceFormat = PixelFormat.Rgba32)
    {
        using var source = NormalizeSource(rgba, width, height, sourceStride, sourceFormat, allow16Bit: true);
        if (!source.Ok) return FailSourceLayout(out bytesWritten, out error);

        var is16BitSource = ImgCs.Primitives.Pixels.PixelFormatInfo.Is16Bit(source.SourceFormat);
        if (options.BitDepth == 16 && !is16BitSource)
        {
            bytesWritten = 0;
            error = EncodeError.InvalidArgument;
            return false;
        }

        // BitDepth=8 时 16 位源按 (v + 128) / 257 降位；其余情形保留原布局（16 位源直写 16 位 PNG）。
        using var downcast = is16BitSource && options.BitDepth == 8
            ? Downcast16ToRgba8(source.Pixels, width, height, source.Stride, source.SourceFormat)
            : default;
        var pixels = downcast.Ok ? downcast.Pixels : source.Pixels;
        var effectiveStride = downcast.Ok ? downcast.Stride : source.Stride;
        var effectiveFormat = downcast.Ok ? PixelFormat.Rgba32 : source.SourceFormat;

        var request = new EncodeRequest<PngEncodeOptions>(new PixelSource(pixels, width, height, effectiveStride, effectiveFormat), destination, options);
        if (!PngCodec.TryEncode(in request, out var result)) return FailEncode(result, out bytesWritten, out error);
        return CompleteEncode(result, out bytesWritten, out error);
    }

    /// <summary>编码 GIF 到调用方缓冲；容量不足时回填所需字节数（FR-E-04）。源布局契约同 <see cref="TryEncodeJpeg"/>。</summary>
    public static bool TryEncodeGif(ReadOnlySpan<byte> rgba, int width, int height, int sourceStride, in GifEncodeOptions options, Span<byte> destination, out int bytesWritten, out EncodeError error, PixelFormat sourceFormat = PixelFormat.Rgba32)
    {
        using var source = NormalizeSource(rgba, width, height, sourceStride, sourceFormat);
        if (!source.Ok) return FailSourceLayout(out bytesWritten, out error);

        var request = new EncodeRequest<GifEncodeOptions>(new PixelSource(source.Pixels, width, height, source.Stride, source.SourceFormat), destination, options);
        if (!GifCodec.TryEncode(in request, out var result)) return FailEncode(result, out bytesWritten, out error);
        return CompleteEncode(result, out bytesWritten, out error);
    }

    /// <summary>
    /// 编码 GIF 动画到调用方缓冲（ADR-030）。每帧的 <see cref="AnimationFrame.Pixels"/> 必须是
    /// canvasWidth × canvasHeight 的已合成 RGBA8（与 <see cref="TryEnumerateFrames"/> 的输出对接）；
    /// 每帧带独立局部调色板，帧间 disposal=2。容量不足时回填所需字节数（FR-E-04）。
    /// </summary>
    public static bool TryEncodeGifFrames(
        ReadOnlySpan<AnimationFrame> frames,
        int canvasWidth,
        int canvasHeight,
        in GifAnimationEncodeOptions options,
        Span<byte> destination,
        out int bytesWritten,
        out EncodeError error)
    {
        bytesWritten = 0;
        error = EncodeError.None;
        _lastEncodeWarnings = EncodeWarning.None; // TP15 入口清零防残值

        if (frames.Length < 1)
        {
            error = EncodeError.InvalidArgument;
            return false;
        }

        if (!ImageSizeLimits.IsValid(canvasWidth, canvasHeight))
        {
            error = EncodeError.DimensionTooLarge;
            return false;
        }

        var expected = (long)canvasWidth * canvasHeight * 4;
        foreach (var frame in frames)
        {
            // TP05/P2-G04：几何须与画布一致且长度匹配，任一不符显式拒绝。
            if (frame.Width != canvasWidth || frame.Height != canvasHeight || frame.Pixels.Length != expected)
            {
                error = EncodeError.InvalidArgument;
                return false;
            }
        }

        if (!GifCodec.TryEncodeAnimation(frames, canvasWidth, canvasHeight, options, destination, out var result))
            return FailEncode(result, out bytesWritten, out error);
        return CompleteEncode(result, out bytesWritten, out error);
    }

    /// <summary>
    /// 动画 WebP 帧序列编码到调用方缓冲（ADR-031）。每帧的 <see cref="AnimationFrame.Pixels"/> 必须是
    /// canvasWidth × canvasHeight 的已合成 RGBA8；多帧写 RIFF/VP8X/ANIM/ANMF，整画布、无帧差；
    /// 单帧退化为同参数静态 WebP。容量不足时回填所需字节数（FR-E-04）。
    /// </summary>
    public static bool TryEncodeWebpFrames(
        ReadOnlySpan<AnimationFrame> frames,
        int canvasWidth,
        int canvasHeight,
        in WebpAnimationEncodeOptions options,
        Span<byte> destination,
        out int bytesWritten,
        out EncodeError error)
    {
        bytesWritten = 0;
        error = EncodeError.None;
        _lastEncodeWarnings = EncodeWarning.None; // TP15 入口清零防残值

        if (frames.Length < 1)
        {
            error = EncodeError.InvalidArgument;
            return false;
        }

        if (!ImageSizeLimits.IsValid(canvasWidth, canvasHeight))
        {
            error = EncodeError.DimensionTooLarge;
            return false;
        }

        var expected = (long)canvasWidth * canvasHeight * 4;
        foreach (var frame in frames)
        {
            if (frame.Width != canvasWidth || frame.Height != canvasHeight || frame.Pixels.Length != expected)
            {
                error = EncodeError.InvalidArgument;
                return false;
            }
        }

        var encoded = WebpCodec.TryEncodeAnimation(frames, canvasWidth, canvasHeight, options, destination, out bytesWritten, out error, out var warnings);
        _lastEncodeWarnings = warnings;
        return encoded;
    }

    /// <summary>
    /// 动画 WebP 帧序列产物的最大字节数（ADR-031）：单帧上界 × 帧数 + 容器与块头开销。
    /// 参数非法时抛 <see cref="ArgumentOutOfRangeException"/>。
    /// </summary>
    public static int GetMaxEncodedSizeWebpFrames(int canvasWidth, int canvasHeight, int frameCount)
    {
        if (!ImageSizeLimits.IsValid(canvasWidth, canvasHeight))
        {
            throw new ArgumentOutOfRangeException(nameof(canvasWidth), $"画布尺寸 {canvasWidth}x{canvasHeight} 超出编码上界允许的范围。");
        }

        if (frameCount < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(frameCount), "帧数至少为 1。");
        }

        return WebpCodec.GetAnimationMaxEncodedSize(canvasWidth, canvasHeight, frameCount);
    }

    /// <summary>
    /// APNG 帧序列编码到调用方缓冲（ADR-031）。每帧的 <see cref="AnimationFrame.Pixels"/> 必须是
    /// canvasWidth × canvasHeight 的已合成 RGBA8；多帧写 acTL + fcTL/IDAT/fdAT，整画布、无混合；
    /// 单帧退化为静态 PNG（无 acTL）。容量不足时回填所需字节数（FR-E-04）。
    /// </summary>
    public static bool TryEncodePngFrames(
        ReadOnlySpan<AnimationFrame> frames,
        int canvasWidth,
        int canvasHeight,
        in ApngEncodeOptions options,
        Span<byte> destination,
        out int bytesWritten,
        out EncodeError error)
    {
        bytesWritten = 0;
        error = EncodeError.None;
        _lastEncodeWarnings = EncodeWarning.None; // TP15 入口清零防残值

        if (frames.Length < 1)
        {
            error = EncodeError.InvalidArgument;
            return false;
        }

        if (!ImageSizeLimits.IsValid(canvasWidth, canvasHeight))
        {
            error = EncodeError.DimensionTooLarge;
            return false;
        }

        var expected = (long)canvasWidth * canvasHeight * 4;
        foreach (var frame in frames)
        {
            if (frame.Width != canvasWidth || frame.Height != canvasHeight || frame.Pixels.Length != expected)
            {
                error = EncodeError.InvalidArgument;
                return false;
            }
        }

        var encoded = PngCodec.TryEncodeFrames(frames, canvasWidth, canvasHeight, options, destination, out bytesWritten, out error, out var warnings);
        _lastEncodeWarnings = warnings;
        return encoded;
    }

    /// <summary>
    /// APNG 帧序列产物的最大字节数（ADR-031）：单帧上界 × 帧数 + 容器与块头开销。
    /// 参数非法时抛 <see cref="ArgumentOutOfRangeException"/>。
    /// </summary>
    public static int GetMaxEncodedSizePngFrames(int canvasWidth, int canvasHeight, int frameCount)
    {
        if (!ImageSizeLimits.IsValid(canvasWidth, canvasHeight))
        {
            throw new ArgumentOutOfRangeException(nameof(canvasWidth), $"画布尺寸 {canvasWidth}x{canvasHeight} 超出编码上界允许的范围。");
        }

        if (frameCount < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(frameCount), "帧数至少为 1。");
        }

        return PngCodec.GetFramesMaxEncodedSize(canvasWidth, canvasHeight, frameCount);
    }

    /// <summary>
    /// GIF 动画产物的最大字节数（ADR-030）：头、循环扩展、每帧局部色表与 LZW 上界之和。
    /// 参数非法时抛 <see cref="ArgumentOutOfRangeException"/>，与 <see cref="GetMaxEncodedSize(int, int, ImageFormat)"/> 一致。
    /// </summary>
    public static int GetMaxEncodedSizeGifFrames(int canvasWidth, int canvasHeight, int frameCount)
    {
        if (!ImageSizeLimits.IsValid(canvasWidth, canvasHeight))
        {
            throw new ArgumentOutOfRangeException(nameof(canvasWidth), $"画布尺寸 {canvasWidth}x{canvasHeight} 超出编码上界允许的范围。");
        }

        if (frameCount < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(frameCount), "帧数至少为 1。");
        }

        var bound = GifCodec.GetAnimationMaxEncodedSize(canvasWidth, canvasHeight, frameCount);
        if (bound > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(frameCount), "帧数与画布尺寸的乘积超出编码上界允许的范围。");
        }

        return (int)bound;
    }

    /// <summary>编码 BMP 到调用方缓冲；容量不足时回填所需字节数（FR-E-04）。源布局契约同 <see cref="TryEncodeJpeg"/>。</summary>
    public static bool TryEncodeBmp(ReadOnlySpan<byte> rgba, int width, int height, int sourceStride, in BmpEncodeOptions options, Span<byte> destination, out int bytesWritten, out EncodeError error, PixelFormat sourceFormat = PixelFormat.Rgba32)
    {
        using var source = NormalizeSource(rgba, width, height, sourceStride, sourceFormat);
        if (!source.Ok) return FailSourceLayout(out bytesWritten, out error);

        var request = new EncodeRequest<BmpEncodeOptions>(new PixelSource(source.Pixels, width, height, source.Stride, source.SourceFormat), destination, options);
        if (!BmpCodec.TryEncode(in request, out var result)) return FailEncode(result, out bytesWritten, out error);
        return CompleteEncode(result, out bytesWritten, out error);
    }

    /// <summary>编码 TIFF 到调用方缓冲；容量不足时回填所需字节数（FR-E-04）。源布局契约同 <see cref="TryEncodeJpeg"/>。</summary>
    public static bool TryEncodeTiff(ReadOnlySpan<byte> rgba, int width, int height, int sourceStride, in TiffEncodeOptions options, Span<byte> destination, out int bytesWritten, out EncodeError error, PixelFormat sourceFormat = PixelFormat.Rgba32)
    {
        using var source = NormalizeSource(rgba, width, height, sourceStride, sourceFormat);
        if (!source.Ok) return FailSourceLayout(out bytesWritten, out error);

        var request = new EncodeRequest<TiffEncodeOptions>(new PixelSource(source.Pixels, width, height, source.Stride, source.SourceFormat), destination, options);
        if (!TiffCodec.TryEncode(in request, out var result)) return FailEncode(result, out bytesWritten, out error);
        return CompleteEncode(result, out bytesWritten, out error);
    }

    /// <summary>编码 TGA 到调用方缓冲；容量不足时回填所需字节数（FR-E-04）。源布局契约同 <see cref="TryEncodeJpeg"/>。</summary>
    public static bool TryEncodeTga(ReadOnlySpan<byte> rgba, int width, int height, int sourceStride, in TgaEncodeOptions options, Span<byte> destination, out int bytesWritten, out EncodeError error, PixelFormat sourceFormat = PixelFormat.Rgba32)
    {
        using var source = NormalizeSource(rgba, width, height, sourceStride, sourceFormat);
        if (!source.Ok) return FailSourceLayout(out bytesWritten, out error);

        var request = new EncodeRequest<TgaEncodeOptions>(new PixelSource(source.Pixels, width, height, source.Stride, source.SourceFormat), destination, options);
        if (!TgaCodec.TryEncode(in request, out var result)) return FailEncode(result, out bytesWritten, out error);
        return CompleteEncode(result, out bytesWritten, out error);
    }

    /// <summary>编码 Netpbm 到调用方缓冲；容量不足时回填所需字节数（FR-E-04）。源布局契约同 <see cref="TryEncodeJpeg"/>。</summary>
    public static bool TryEncodePbm(ReadOnlySpan<byte> rgba, int width, int height, int sourceStride, in PbmEncodeOptions options, Span<byte> destination, out int bytesWritten, out EncodeError error, PixelFormat sourceFormat = PixelFormat.Rgba32)
    {
        using var source = NormalizeSource(rgba, width, height, sourceStride, sourceFormat);
        if (!source.Ok) return FailSourceLayout(out bytesWritten, out error);

        var request = new EncodeRequest<PbmEncodeOptions>(new PixelSource(source.Pixels, width, height, source.Stride, source.SourceFormat), destination, options);
        if (!PbmCodec.TryEncode(in request, out var result)) return FailEncode(result, out bytesWritten, out error);
        return CompleteEncode(result, out bytesWritten, out error);
    }

    /// <summary>编码 QOI 到调用方缓冲；容量不足时回填所需字节数（FR-E-04）。源布局契约同 <see cref="TryEncodeJpeg"/>。</summary>
    public static bool TryEncodeQoi(ReadOnlySpan<byte> rgba, int width, int height, int sourceStride, Span<byte> destination, out int bytesWritten, out EncodeError error, PixelFormat sourceFormat = PixelFormat.Rgba32)
    {
        using var source = NormalizeSource(rgba, width, height, sourceStride, sourceFormat);
        if (!source.Ok) return FailSourceLayout(out bytesWritten, out error);

        var request = new EncodeRequest<EmptyEncodeConfig>(new PixelSource(source.Pixels, width, height, source.Stride, source.SourceFormat), destination, default);
        if (!QoiCodec.TryEncode(in request, out var result)) return FailEncode(result, out bytesWritten, out error);
        return CompleteEncode(result, out bytesWritten, out error);
    }

    /// <summary>编码 WebP 无损图像到调用方缓冲；容量不足时回填所需字节数（FR-E-04）。源布局契约同 <see cref="TryEncodeJpeg"/>。</summary>
    public static bool TryEncodeWebp(ReadOnlySpan<byte> rgba, int width, int height, int sourceStride, Span<byte> destination, out int bytesWritten, out EncodeError error, PixelFormat sourceFormat = PixelFormat.Rgba32)
    {
        using var source = NormalizeSource(rgba, width, height, sourceStride, sourceFormat);
        if (!source.Ok) return FailSourceLayout(out bytesWritten, out error);

        var request = new EncodeRequest<EmptyEncodeConfig>(new PixelSource(source.Pixels, width, height, source.Stride, source.SourceFormat), destination, default);
        if (!WebpCodec.TryEncode(in request, out var result)) return FailEncode(result, out bytesWritten, out error);
        return CompleteEncode(result, out bytesWritten, out error);
    }

    /// <summary>编码 WebP 无损图像（ADR-035，IR-18）：接受 effort 与元数据选项。源布局契约同 <see cref="TryEncodeJpeg"/>。</summary>
    public static bool TryEncodeWebpLossless(ReadOnlySpan<byte> rgba, int width, int height, int sourceStride, in WebpLosslessEncodeOptions options, Span<byte> destination, out int bytesWritten, out EncodeError error, PixelFormat sourceFormat = PixelFormat.Rgba32)
    {
        using var source = NormalizeSource(rgba, width, height, sourceStride, sourceFormat);
        if (!source.Ok) return FailSourceLayout(out bytesWritten, out error);

        var request = new EncodeRequest<WebpLosslessEncodeOptions>(new PixelSource(source.Pixels, width, height, source.Stride, source.SourceFormat), destination, options);
        if (!WebpCodec.TryEncodeLossless(in request, out var result)) return FailEncode(result, out bytesWritten, out error);
        return CompleteEncode(result, out bytesWritten, out error);
    }

    /// <summary>编码 ICO 到调用方缓冲；单尺寸，条目用 PNG。容量不足时回填所需字节数（FR-E-04）。源布局契约同 <see cref="TryEncodeJpeg"/>。</summary>
    public static bool TryEncodeIco(ReadOnlySpan<byte> rgba, int width, int height, int sourceStride, Span<byte> destination, out int bytesWritten, out EncodeError error, PixelFormat sourceFormat = PixelFormat.Rgba32)
        => TryEncodeIcon(rgba, width, height, sourceStride, 0, 0, isCursor: false, destination, out bytesWritten, out error, sourceFormat);

    /// <summary>编码 CUR 到调用方缓冲；单尺寸，条目用 PNG，热点由选项给出。源布局契约同 <see cref="TryEncodeJpeg"/>。</summary>
    public static bool TryEncodeCur(ReadOnlySpan<byte> rgba, int width, int height, int sourceStride, in CurEncodeOptions options, Span<byte> destination, out int bytesWritten, out EncodeError error, PixelFormat sourceFormat = PixelFormat.Rgba32)
        => TryEncodeIcon(rgba, width, height, sourceStride, options.HotspotX, options.HotspotY, isCursor: true, destination, out bytesWritten, out error, sourceFormat);

    /// <summary>
    /// 编码 WebP 有损图像到调用方缓冲；容量不足时回填所需字节数（FR-E-04）。
    /// 产品能力按 ADR-026 于 2026-12-06 公开；体积与 PSNR 未达公开判据，属已知差距。
    /// 源布局契约同 <see cref="TryEncodeJpeg"/>。
    /// </summary>
    public static bool TryEncodeWebpLossy(ReadOnlySpan<byte> rgba, int width, int height, int sourceStride, in WebpLossyEncodeOptions options, Span<byte> destination, out int bytesWritten, out EncodeError error, PixelFormat sourceFormat = PixelFormat.Rgba32)
    {
        using var source = NormalizeSource(rgba, width, height, sourceStride, sourceFormat);
        if (!source.Ok) return FailSourceLayout(out bytesWritten, out error);

        var request = new EncodeRequest<WebpLossyEncodeOptions>(new PixelSource(source.Pixels, width, height, source.Stride, source.SourceFormat), destination, options);
        if (!WebpCodec.TryEncodeLossy(in request, out var result)) return FailEncode(result, out bytesWritten, out error);
        return CompleteEncode(result, out bytesWritten, out error);
    }

    private static bool FailSourceLayout(out int bytesWritten, out EncodeError error)
    {
        bytesWritten = 0;
        error = EncodeError.InvalidArgument;
        return false;
    }

    private static bool FailEncode(in EncodeResult result, out int bytesWritten, out EncodeError error)
    {
        bytesWritten = result.BytesWrittenOrRequired;
        error = result.Error;
        _lastEncodeWarnings = result.Warnings;
        return false;
    }

    private static bool CompleteEncode(in EncodeResult result, out int bytesWritten, out EncodeError error)
    {
        bytesWritten = result.BytesWrittenOrRequired;
        error = result.Error;
        _lastEncodeWarnings = result.Warnings;
        return true;
    }

    [ThreadStatic]
    private static EncodeWarning _lastEncodeWarnings;

    /// <summary>
    /// 最近一次编码跳过的元数据项（ADR-035，IR-02）。按线程记录，供诊断与可观察性；
    /// 编码成功与失败都会写入，调用前无需重置。正常编码返回 <see cref="EncodeWarning.None"/>。
    /// </summary>
    public static EncodeWarning LastEncodeWarnings => _lastEncodeWarnings;
}
