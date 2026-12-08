using ImgCs.Codecs.Exr;
using ImgCs.Codecs.Jpeg;
using ImgCs.Codecs.Png;
using ImgCs.Codecs.Qoi;
using ImgCs.Core;
using ImgCs.Core.Capabilities;
using ImgCs.Primitives.Memory;
using ImgCs.Primitives.Pixels;
using ImgCs.Codecs.Pbm;
using ImgCs.Codecs.Bmp;
using ImgCs.Codecs.Tga;
using ImgCs.Codecs.Gif;
using ImgCs.Codecs.Tiff;
using ImgCs.Codecs.Webp;

namespace ImgCs;

/// <summary>
/// 门面：格式识别与编解码入口。全部静态方法，按格式 switch 分派，热路径无接口与虚调用。
/// </summary>
public static partial class ImageCodec
{
    /// <summary>从前缀字节判定格式（FR-A-01）。无法识别返回 <see cref="ImageFormat.Unknown"/>。</summary>
    public static ImageFormat DetectFormat(ReadOnlySpan<byte> data) => FormatDetector.Detect(data);

    /// <summary>
    /// 按解码安全上限读取图像头信息而不完整解码（FR-D-03）。
    /// <paramref name="options"/> 的 <see cref="DecodeOptions.ApplyOrientation"/> 生效时，
    /// 返回的是输出坐标系尺寸（JPEG Orientation 5..8 宽高互换），按此分配缓冲再解码不会
    /// 被 <see cref="DecodeError.DestinationTooSmall"/> 拒绝。
    /// </summary>
    public static bool TryReadInfo(ReadOnlySpan<byte> data, out ImageInfo info, out DecodeError error, in DecodeOptions options = default)
    {
        if (!TryReadSourceInfo(data, out info, out error, options)) return false;
        info = ResolveOutputInfo(data, info, options);
        return true;
    }

    /// <summary>源坐标系头信息（不做 Orientation 翻转）。中转缓冲分配与 region 判定要按源尺寸。</summary>
    private static bool TryReadSourceInfo(ReadOnlySpan<byte> data, out ImageInfo info, out DecodeError error, in DecodeOptions options)
    {
        if (!TryDecodeCore(data, default, 0, DecodeMode.InfoOnly, options, out var result)) return Fail(result, out info, out error);
        info = EnrichInfo(result.Info, data, infoOnly: true);
        error = result.Error;
        return true;
    }

    /// <summary>16 位布局请求：源位深超过 8 时判定为应拒绝（ADR-022 决策 3）。头部不可读时返回 false，交由后续路径报具体错误。</summary>
    private static bool RejectsHighDepthSource(ReadOnlySpan<byte> data, in DecodeOptions options) =>
        TryReadSourceInfo(data, out var headerInfo, out _, options) && headerInfo.BitsPerChannel > 8;

    /// <summary>
    /// 方向选项是否对该输入生效（B-3）：开关打开且格式声明 <see cref="DecodeCapability.Orientation"/>。
    /// 未声明能力的格式忽略该开关，避免无谓的整图中转；开关关闭时不做格式探测。
    /// </summary>
    private static bool ShouldApplyOrientation(ReadOnlySpan<byte> data, in DecodeOptions options) =>
        options.ApplyOrientation &&
        CodecCapabilityTable.SupportsDecode(FormatDetector.Detect(data), DecodeCapability.Orientation);

    /// <summary>按解码安全上限解码到调用方缓冲；目标不足返回 DestinationTooSmall（FR-D-02）。</summary>
    public static bool TryDecodeInto(ReadOnlySpan<byte> data, Span<byte> destination, int destinationStride, out ImageInfo info, out DecodeError error, in DecodeOptions options = default)
    {
        if (GetBytesPerPixel(options.PixelFormat) == 0)
        {
            info = default;
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        if (options.PixelFormat == PixelFormat.Rgba32 && !ShouldApplyOrientation(data, options))
        {
            if (!TryDecodeCore(data, destination, destinationStride, DecodeMode.DecodeInto, options, out var result)) return Fail(result, out info, out error);
            info = EnrichInfo(result.Info, data, infoOnly: false);
            error = result.Error;
            return true;
        }

        // 16 位源 + 16 位布局：PNG 直出（ADR-035，IR-11）；其余格式显式拒绝（ADR-022 决策 3）。
        // 8 位源仍走既有升位路径（v * 257），不进入本分支。
        if (PixelFormatInfo.Is16Bit(options.PixelFormat) && RejectsHighDepthSource(data, options))
        {
            if (FormatDetector.Detect(data) == ImageFormat.Png) return TryDecodePng16Into(data, destination, destinationStride, out info, out error, options);
            info = default;
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        // PNG 灰度直写（IR-06 6b）：调色板/交错形态由 helper 返回 false，继续走中转。
        if (options.PixelFormat == PixelFormat.Gray8 && FormatDetector.Detect(data) == ImageFormat.Png && TryDecodePngGray8Into(data, destination, destinationStride, out info, out error, options)) return true;

        // JPEG 直写（IR-06 6b）：Rgb24 任意源形态；Gray8 只对单分量源。其余回退中转。
        if (options.PixelFormat == PixelFormat.Rgb24 && FormatDetector.Detect(data) == ImageFormat.Jpeg &&
            TryDecodeJpegLayoutInto(data, destination, destinationStride, out info, out error, options, bytesPerPixel: 3)) return true;
        if (options.PixelFormat == PixelFormat.Gray8 && FormatDetector.Detect(data) == ImageFormat.Jpeg && TryReadSourceInfo(data, out var jpegHeader, out _, options) && jpegHeader.IsGrayscale &&
            TryDecodeJpegLayoutInto(data, destination, destinationStride, out info, out error, options, bytesPerPixel: 1)) return true;

        // 需要中转的情形（非 Rgba32 布局，或需按 EXIF Orientation 重排，见 ADR-016 / ADR-018）。
        // T-O04：统一池租借 RGBA8 中转（避免整图 GC 分配）；Orientation 的池 scratch 在
        // ApplyOrientationInto 内，输出直写调用方缓冲，中间物 finally 归还。
        if (!TryReadSourceInfo(data, out var headerInfo, out error, options))
        {
            info = default;
            return false;
        }

        var temporaryBytes = (long)headerInfo.Width * headerInfo.Height * 4;
        if (temporaryBytes > int.MaxValue)
        {
            info = default;
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        var temporary = BufferPool.Rent((int)temporaryBytes);
        try
        {
            if (!TryDecodeCore(data, temporary, headerInfo.Width * 4, DecodeMode.DecodeInto, options, out var decoded))
            {
                return Fail(decoded, out info, out error);
            }

            var decodedInfo = EnrichInfo(decoded.Info, data, infoOnly: false);

            // 后置复检：预检与解码所见位深不一致时仍显式拒绝，不静默降质。
            if (PixelFormatInfo.Is16Bit(options.PixelFormat) && decodedInfo.BitsPerChannel > 8)
            {
                info = default;
                error = DecodeError.UnsupportedFeature;
                return false;
            }

            info = decodedInfo;
            if (options.ApplyOrientation)
            {
                return FacadePost.ApplyOrientationInto(temporary, ref info, data, destination, destinationStride, options.PixelFormat, out error);
            }

            return FacadePost.ConvertLayout(temporary, decodedInfo, destination, destinationStride, options.PixelFormat, out error);
        }
        finally
        {
            BufferPool.Return(temporary);
        }
    }

    /// <summary>解码为新建缓冲；默认 RGBA8，<see cref="DecodeOptions.PixelFormat"/> 指定其它布局时按该布局分配。</summary>
    /// <remarks>
    /// 多页容器：TIFF 多页返回 <see cref="DecodeError.UnsupportedFeature"/>（单页入口不静默取第 0 页，
    /// 测试锁定）；GIF / APNG / 动画 WebP 返回首帧。多页与动画分别走
    /// <see cref="TryDecodePage"/> 与 <see cref="TryEnumerateFrames"/>。
    /// </remarks>
    public static bool TryDecode(ReadOnlySpan<byte> data, out byte[] rgba, out ImageInfo info, out DecodeError error, in DecodeOptions options = default)
    {
        rgba = [];
        if (GetBytesPerPixel(options.PixelFormat) == 0)
        {
            info = default;
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        // 16 位源 + 16 位布局：PNG 直出（ADR-035，IR-11）；其余格式显式拒绝（理由同 TryDecodeInto）。
        if (PixelFormatInfo.Is16Bit(options.PixelFormat) && RejectsHighDepthSource(data, options))
        {
            if (FormatDetector.Detect(data) == ImageFormat.Png) return TryDecodePng16Allocate(data, out rgba, out info, out error, options);
            info = default;
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        if (!TryDecodeCore(data, default, 0, DecodeMode.DecodeAllocate, options, out var result)) return Fail(result, out info, out error);
        info = EnrichInfo(result.Info, data, infoOnly: false);
        error = result.Error;
        var source = result.AllocatedRgba!;

        // 后置复检：预检与解码所见位深不一致时仍显式拒绝。
        if (PixelFormatInfo.Is16Bit(options.PixelFormat) && info.BitsPerChannel > 8)
        {
            rgba = [];
            info = default;
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        if (options.ApplyOrientation)
        {
            FacadePost.ApplyOrientation(ref source, ref info, data);
        }

        if (options.PixelFormat == PixelFormat.Rgba32)
        {
            rgba = source;
            return true;
        }

        rgba = FacadePost.ConvertAllocate(source, info, options.PixelFormat);
        return true;
    }

    private static bool Fail(in DecodeResult result, out ImageInfo info, out DecodeError error)
    {
        info = default;
        error = result.Error;
        return false;
    }

    /// <summary>
    /// 补齐头信息里的元数据字段（ADR-035，IR-03）：Orientation 与 HasIccProfile 只扫块头或 IFD entry，
    /// 不读取载荷、不解压 profile。FrameCount 只在 InfoOnly 路径补（动画帧计数需扫全部帧头），
    /// 解码路径保留 codec 已解析的值（WebP 动画容器在容器解析阶段即得帧数）。
    /// </summary>
    private static ImageInfo EnrichInfo(ImageInfo info, ReadOnlySpan<byte> data, bool infoOnly)
    {
        var orientation = info.Orientation;
        var hasIcc = info.HasIccProfile;
        if (info.Format is ImageFormat.Jpeg or ImageFormat.Png or ImageFormat.Webp or ImageFormat.Tiff)
        {
            orientation = (byte)FacadePost.ReadOrientation(info.Format, data);
            hasIcc = MetadataPresence.HasIccProfile(info.Format, data);
        }

        var frameCount = info.FrameCount;
        if (infoOnly && frameCount <= 1)
        {
            frameCount = info.Format switch
            {
                ImageFormat.Gif when GifFrameReader.TryReadAnimationInfo(data, out var gifInfo, out _) => gifInfo.FrameCount,
                ImageFormat.Png when PngFrameReader.TryReadAnimationInfo(data, out var pngInfo, out _) => pngInfo.FrameCount,
                _ => frameCount,
            };
        }

        return new ImageInfo(
            info.Format,
            info.Width,
            info.Height,
            info.BitsPerChannel,
            info.HasAlpha,
            info.IsInterlaced,
            orientation,
            hasIcc,
            info.IsGrayscale,
            info.IsLossless,
            frameCount);
    }

    private static bool TryDecodeCore(ReadOnlySpan<byte> data, Span<byte> destination, int stride, DecodeMode mode, in DecodeOptions options, out DecodeResult result) =>
        TryDecodeCore(data, destination, stride, mode, options, out result, 0, int.MaxValue);

    private static bool TryDecodeCore(ReadOnlySpan<byte> data, Span<byte> destination, int stride, DecodeMode mode, in DecodeOptions options, out DecodeResult result, int rowStart, int rowEnd)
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

        var request = new DecodeRequest(data, new PixelDestination(destination, stride), options, mode, rowStart, rowEnd);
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

    /// <summary>
    /// float 输出域的解码核心（ADR-022 决策 2）。与 byte 域共用 codec 入口，
    /// 门面按域路由；能力表保证只有声明 Float32 的格式进入。
    /// </summary>
    private static bool TryDecodeCoreFloat(
        ReadOnlySpan<byte> data,
        Span<float> destination,
        int destinationStride,
        DecodeMode mode,
        in DecodeOptions options,
        out DecodeResult result)
    {
        // 与 byte 域同判据（S-14）：空输入归长度不足。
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

        if (!CodecCapabilityTable.SupportsDecode(format, DecodeCapability.Float32))
        {
            result = DecodeResult.Failure(DecodeError.UnsupportedFeature);
            return false;
        }

        var request = new DecodeRequest(data, destination, destinationStride, options, mode);
        return format switch
        {
            ImageFormat.Tiff => TiffCodec.TryDecode(in request, out result),
            ImageFormat.Exr => ExrCodec.TryDecode(in request, out result),
            _ => FailUnsupportedDecode(out result),
        };
    }

    private static bool FailUnsupportedDecode(out DecodeResult result)
    {
        result = DecodeResult.Failure(DecodeError.UnsupportedFeature);
        return false;
    }

    /// <summary>
    /// 像素布局的每像素字节数，用于按目标布局计算 stride 与容量（FR-D-09）。
    /// 未定义的枚举值返回 0，调用方据此判失败；位深为返回值乘 8。
    /// 保留此入口（ADR-025 §5），实现转发到 <see cref="PixelFormatExtensions.GetBytesPerPixel"/>；
    /// 推导在 Abstractions 内（ADR-027），与图像处理层共用同一份。
    /// </summary>
    public static int GetBytesPerPixel(PixelFormat format) => format.GetBytesPerPixel();

    /// <summary>
    /// 编码所需的最大字节上界；格式未实现编码方向时返回 0。
    /// 非法尺寸（非正、超过全库上限，或超过格式自身上限，如 ICO/CUR 的 256）抛
    /// <see cref="ArgumentOutOfRangeException"/>：0 只表示「该格式没有编码方向」，不表示尺寸错误（ADR-027 裁决 2 的上界双语义）。
    /// </summary>
    public static int GetMaxEncodedSize(int width, int height, ImageFormat format)
    {
        if (!ImageSizeLimits.IsValidAboveDefault(width, height))
        {
            throw new ArgumentOutOfRangeException(nameof(width), $"尺寸 {width}x{height} 超出编码上界允许的范围。");
        }

        return format switch
        {
            ImageFormat.Jpeg => JpegCodec.GetMaxEncodedSize(width, height),
            ImageFormat.Png => PngCodec.GetMaxEncodedSize(width, height),
            ImageFormat.Qoi => QoiCodec.GetMaxEncodedSize(width, height),
            ImageFormat.Pbm => PbmCodec.GetMaxEncodedSize(width, height),
            ImageFormat.Bmp => BmpCodec.GetMaxEncodedSize(width, height),
            ImageFormat.Tga => TgaCodec.GetMaxEncodedSize(width, height),
            ImageFormat.Gif => GifCodec.GetMaxEncodedSize(width, height),
            ImageFormat.Tiff => TiffCodec.GetMaxEncodedSize(width, height),
            ImageFormat.Webp => WebpCodec.GetMaxEncodedSize(width, height),
            ImageFormat.Ico or ImageFormat.Cur => GetMaxIconEncodedSize(width, height),
            ImageFormat.Ani => 0,
            ImageFormat.Exr => ExrCodec.GetMaxEncodedSize(width, height),
            _ => 0,
        };
    }
}
