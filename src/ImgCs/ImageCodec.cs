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
    /// 多页 TIFF 返回第 0 页头信息（ADR-036），动画 WebP 返回 VP8X 画布信息（ADR-032）。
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

        // 方向生效时直写会产出未转正像素（P0-G02/TP01）：统一回退中转收口（D2）。
        // TP13 子集：格式只探测一次并随判定传递（原内联 Detect 在本方法重复五次）。
        var detected = FormatDetector.Detect(data);
        var orientationApplies = options.ApplyOrientation &&
            CodecCapabilityTable.SupportsDecode(detected, DecodeCapability.Orientation);
        if (options.PixelFormat == PixelFormat.Rgba32 && !orientationApplies)
        {
            if (!TryDecodeCore(data, destination, destinationStride, DecodeMode.DecodeInto, options, out var result)) return Fail(result, out info, out error);
            info = EnrichInfo(result.Info, data, infoOnly: false);
            error = result.Error;
            return true;
        }

        // 16 位源 + 16 位布局：PNG 直出（ADR-035，IR-11）与 TIFF 直出（ADR-037）；其余格式显式拒绝（ADR-022 决策 3）。
        if (PixelFormatInfo.Is16Bit(options.PixelFormat) && RejectsHighDepthSource(data, options))
        {
            if (detected == ImageFormat.Png && !orientationApplies) return TryDecodePng16Into(data, destination, destinationStride, out info, out error, options);
            if (detected == ImageFormat.Tiff) return TryDecodeTiff16Into(data, destination, destinationStride, out info, out error, options);
            info = default;
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        // PNG 灰度直写（IR-06 6b）：调色板/交错形态由 helper 返回 false，继续走中转。
        if (!orientationApplies && options.PixelFormat == PixelFormat.Gray8 && detected == ImageFormat.Png && TryDecodePngGray8Into(data, destination, destinationStride, out info, out error, options)) return true;

        // JPEG 直写（IR-06 6b）：Rgb24 任意源形态；Gray8 只对单分量源。其余回退中转。
        // TP13-a：ScaledDecoder 已支持目标布局，ScaleDenom>1 不再整体回退中转。
        if (!orientationApplies && options.PixelFormat == PixelFormat.Rgb24 && detected == ImageFormat.Jpeg &&
            TryDecodeJpegLayoutInto(data, destination, destinationStride, out info, out error, options, bytesPerPixel: 3)) return true;
        if (!orientationApplies && options.PixelFormat == PixelFormat.Gray8 && detected == ImageFormat.Jpeg && TryReadSourceInfo(data, out var jpegHeader, out _, options) && jpegHeader.IsGrayscale &&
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
                return FacadePost.ApplyOrientationInto(temporary, ref info, destination, destinationStride, options.PixelFormat, out error);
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
    /// 测试锁定）；GIF / APNG 返回首帧，动画 WebP 返回 <see cref="DecodeError.UnsupportedFeature"/>。
    /// 多页与首帧统一入口见 <see cref="TryDecodeFirstFrame"/>；逐页与逐帧走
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

        // 16 位源 + 16 位布局：PNG 直出（ADR-035，IR-11）与 TIFF 直出（ADR-037）；其余格式显式拒绝（理由同 TryDecodeInto）。
        // TP01：方向生效时 PNG16 直出同样绕过转正（P0-G02 的分配路径同族），此处回落
        // DecodeAllocate + ApplyOrientation + 升位转换收口，与 TryDecodeInto 同一判定。
        if (PixelFormatInfo.Is16Bit(options.PixelFormat) && RejectsHighDepthSource(data, options))
        {
            var detected16 = FormatDetector.Detect(data);
            if (detected16 == ImageFormat.Png &&
                !ShouldApplyOrientation(data, options)) return TryDecodePng16Allocate(data, out rgba, out info, out error, options);
            if (detected16 == ImageFormat.Tiff) return TryDecodeTiff16Allocate(data, out rgba, out info, out error, options);
            info = default;
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        // TP13-c（首批）：无方向时 JPEG 的 Rgb24/Gray8 与 PNG 的 Gray8 直接按目标布局
        // 分配并写出，省去 RGBA 整图中间缓冲及随后的整图转换；不支持直写的形态
        // （灰度 JPEG 以外不支持 Gray8、PNG 调色板/交错、16 位源升位）仍走下方既有路径。
        // 方向生效时 FacadePost.ApplyOrientation 按 RGBA8 契约工作，故不启用直写。
        var detectedAllocate = FormatDetector.Detect(data);
        var orientationAppliesAllocate = ShouldApplyOrientation(data, options);
        if (!orientationAppliesAllocate)
        {
            if (detectedAllocate == ImageFormat.Jpeg && options.PixelFormat == PixelFormat.Rgb24)
            {
                return TryDecodeLayoutAllocate(data, out rgba, out info, out error, options, bytesPerPixel: 3);
            }

            if (detectedAllocate == ImageFormat.Jpeg && options.PixelFormat == PixelFormat.Gray8 &&
                TryReadSourceInfo(data, out var jpegGrayHeader, out _, options) && jpegGrayHeader.IsGrayscale)
            {
                return TryDecodeLayoutAllocate(data, out rgba, out info, out error, options, bytesPerPixel: 1);
            }

            if (detectedAllocate == ImageFormat.Png && options.PixelFormat == PixelFormat.Gray8)
            {
                if (TryDecodePngGray8Allocate(data, out rgba, out info, out error, options))
                {
                    return true;
                }

                // PNG 灰度助手只覆盖非交错、非调色板形态；其余形态回落主路径完整解码再转换。
                if (error != DecodeError.UnsupportedFeature)
                {
                    info = default;
                    return false;
                }
            }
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
            FacadePost.ApplyOrientation(ref source, ref info);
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
    /// InfoOnly 帧数补充（ADR-035，IR-03）：FrameCount 只在 InfoOnly 路径补（动画帧计数需扫全部帧头），
    /// 解码路径保留 codec 已解析的值（WebP 动画容器在容器解析阶段即得帧数）。
    /// Orientation 与 HasIccProfile 已在各 codec 构造点自填（TP13-b），门面不再重扫。
    /// </summary>
    private static ImageInfo EnrichInfo(ImageInfo info, ReadOnlySpan<byte> data, bool infoOnly)
    {
        var orientation = info.Orientation;
        var hasIcc = info.HasIccProfile;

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
        // 取消（TP01，与 byte 域对称）：入口先判一次，解码器在行级或块级边界再判。
        if (options.CancellationToken.IsCancellationRequested)
        {
            result = DecodeResult.Failure(DecodeError.Cancelled);
            return false;
        }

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
        // TP10/D4：与 TryEncode* 同口径（默认 1 亿），废止 5 亿上界的解析层口径外泄。
        if (!ImageSizeLimits.IsValid(width, height))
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
