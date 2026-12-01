using ImgCs.Codecs.Jpeg;
using ImgCs.Codecs.Png;
using ImgCs.Core;
using ImgCs.Core.Memory;
using ImgCs.Codecs.Qoi;
using ImgCs.Codecs.Pbm;
using ImgCs.Codecs.Bmp;
using ImgCs.Codecs.Tga;
using ImgCs.Codecs.Gif;
using ImgCs.Codecs.Tiff;
using ImgCs.Codecs.Webp;

namespace ImgCs;

/// <summary>
/// 门面：格式识别、能力查询与编解码入口。
/// 形态见 ADR-007：全部静态方法，按格式 switch 分派，热路径无接口与虚调用。
/// </summary>
public static class ImageCodec
{
    /// <summary>首版支持的格式数（与 docs/format-scope.md 第 2 节一致）。</summary>
    public const int SupportedFormatCount = 9;

    /// <summary>从前缀字节判定格式（FR-A-01）。无法识别返回 <see cref="ImageFormat.Unknown"/>。</summary>
    public static ImageFormat DetectFormat(ReadOnlySpan<byte> data) => FormatDetector.Detect(data);

    /// <summary>该格式是否提供解码方向。</summary>
    public static bool IsDecodeSupported(ImageFormat format) => CapabilityMatrix.IsDecodeSupported(format);

    /// <summary>该格式是否提供编码方向。</summary>
    public static bool IsEncodeSupported(ImageFormat format) => CapabilityMatrix.IsEncodeSupported(format);

    /// <summary>
    /// 该格式的默认编码选项（每次返回新实例；属性为 <c>init</c>，构造后不可变）。
    /// 格式不提供编码方向（含 <see cref="ImageFormat.Unknown"/>）时返回 <c>null</c>。
    /// </summary>
    /// <remarks>
    /// 默认值单一事实源是各选项类型的属性初始值；本方法只负责按格式构造，不重复写数值（ADR-009 决策 3）。
    /// </remarks>
    public static EncodeOptions? GetDefaultOptions(ImageFormat format) => format switch
    {
        ImageFormat.Jpeg => new JpegEncodeOptions(),
        ImageFormat.Png => new PngEncodeOptions(),
        ImageFormat.Qoi => new QoiEncodeOptions(),
        ImageFormat.Pbm => new PbmEncodeOptions(),
        ImageFormat.Bmp => new BmpEncodeOptions(),
        ImageFormat.Tga => new TgaEncodeOptions(),
        ImageFormat.Gif => new GifEncodeOptions(),
        ImageFormat.Tiff => new TiffEncodeOptions(),
        ImageFormat.Webp => new WebpEncodeOptions(),
        _ => null,
    };

    /// <summary>读取图像头信息而不完整解码（FR-D-03）。</summary>
    public static bool TryReadInfo(ReadOnlySpan<byte> data, out ImageInfo info, out DecodeError error) =>
        TryReadInfo(data, out info, out error, DecodeOptions.Default);

    /// <summary>按解码安全上限读取图像头信息；旧签名行为不变。</summary>
    public static bool TryReadInfo(ReadOnlySpan<byte> data, out ImageInfo info, out DecodeError error, DecodeOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (ReferenceEquals(options, DecodeOptions.Default)) return TryReadInfoCore(data, out info, out error);

        var context = DecodeContext.From(options);
        if (!context.IsInputLengthValid(data.Length))
        {
            info = default;
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        if (!TryReadInfoCore(data, out info, out error)) return false;
        if (!context.IsValid(info.Width, info.Height))
        {
            info = default;
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        return true;
    }

    private static bool TryReadInfoCore(ReadOnlySpan<byte> data, out ImageInfo info, out DecodeError error)
    {
        var format = FormatDetector.Detect(data);
        switch (format)
        {
            case ImageFormat.Jpeg:
                return JpegCodec.TryReadInfo(data, out info, out error);

            case ImageFormat.Png:
                return PngCodec.TryReadInfo(data, out info, out error);

            case ImageFormat.Qoi:
                return QoiCodec.TryReadInfo(data, out info, out error);

            case ImageFormat.Pbm:
                return PbmCodec.TryReadInfo(data, out info, out error);

            case ImageFormat.Bmp:
                return BmpCodec.TryReadInfo(data, out info, out error);

            case ImageFormat.Tga:
                return TgaCodec.TryReadInfo(data, out info, out error);

            case ImageFormat.Gif:
                return GifCodec.TryReadInfo(data, out info, out error);

            case ImageFormat.Tiff:
                return TiffCodec.TryReadInfo(data, out info, out error);

            case ImageFormat.Webp:
                return WebpCodec.TryReadInfo(data, out info, out error);

            default:
                info = default;
                error = format == ImageFormat.Unknown ? DecodeError.InvalidSignature : DecodeError.UnsupportedFeature;
                return false;
        }
    }

    /// <summary>解码到调用方缓冲（RGBA8，行步长为字节）。目标不足返回 DestinationTooSmall（FR-D-02）。</summary>
    public static bool TryDecodeInto(ReadOnlySpan<byte> data, Span<byte> destination, int destinationStride, out ImageInfo info, out DecodeError error) =>
        TryDecodeInto(data, destination, destinationStride, out info, out error, DecodeOptions.Default);

    /// <summary>按解码安全上限解码到调用方缓冲；默认选项与旧签名行为一致。</summary>
    public static bool TryDecodeInto(ReadOnlySpan<byte> data, Span<byte> destination, int destinationStride, out ImageInfo info, out DecodeError error, DecodeOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (ReferenceEquals(options, DecodeOptions.Default)) return TryDecodeIntoCore(data, destination, destinationStride, out info, out error);

        if (!TryReadInfo(data, out info, out error, options)) return false;
        if (!DestinationGuard.Ensure(destination, destinationStride, info.Width, info.Height, out error)) return false;
        return TryDecodeIntoCore(data, destination, destinationStride, out info, out error);
    }

    private static bool TryDecodeIntoCore(ReadOnlySpan<byte> data, Span<byte> destination, int destinationStride, out ImageInfo info, out DecodeError error)
    {
        var format = FormatDetector.Detect(data);
        switch (format)
        {
            case ImageFormat.Jpeg:
                return JpegCodec.TryDecodeInto(data, destination, destinationStride, out info, out error);

            case ImageFormat.Png:
                return PngCodec.TryDecodeInto(data, destination, destinationStride, out info, out error);

            case ImageFormat.Qoi:
                return QoiCodec.TryDecodeInto(data, destination, destinationStride, out info, out error);

            case ImageFormat.Pbm:
                return PbmCodec.TryDecodeInto(data, destination, destinationStride, out info, out error);

            case ImageFormat.Bmp:
                return BmpCodec.TryDecodeInto(data, destination, destinationStride, out info, out error);

            case ImageFormat.Tga:
                return TgaCodec.TryDecodeInto(data, destination, destinationStride, out info, out error);

            case ImageFormat.Gif:
                return GifCodec.TryDecodeInto(data, destination, destinationStride, out info, out error);

            case ImageFormat.Tiff:
                return TiffCodec.TryDecodeInto(data, destination, destinationStride, out info, out error);

            case ImageFormat.Webp:
                return WebpCodec.TryDecodeInto(data, destination, destinationStride, out info, out error);

            default:
                info = default;
                error = format == ImageFormat.Unknown ? DecodeError.InvalidSignature : DecodeError.UnsupportedFeature;
                return false;
        }
    }

    /// <summary>解码为新建的 RGBA8 缓冲。</summary>
    public static bool TryDecode(ReadOnlySpan<byte> data, out byte[] rgba, out ImageInfo info, out DecodeError error)
    {
        rgba = [];
        if (!TryReadInfo(data, out info, out error)) return false;

        var required = info.RgbaByteCount;
        if (required > int.MaxValue)
        {
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        var buffer = new byte[required];
        if (!TryDecodeInto(data, buffer, info.Width * 4, out info, out error)) return false;
        rgba = buffer;
        return true;
    }

    /// <summary>
    /// 从流解码（薄适配）：把流整体读入池缓冲后交给跨度入口。
    /// </summary>
    /// <remarks>
    /// 非零拷贝：输入多一次整体读入，产物多一次整帧分配。流入口只解决"手上只有 Stream"的接入问题，
    /// 需要零拷贝时应改用 <see cref="TryDecodeInto"/>。流须可读，否则按编程错误抛异常（架构第 8 节）。
    /// </remarks>
    public static bool TryDecode(Stream source, out byte[] rgba, out ImageInfo info, out DecodeError error)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!source.CanRead) throw new ArgumentException("流必须可读。", nameof(source));

        rgba = [];
        info = default;

        if (source.CanSeek && source.Length - source.Position > int.MaxValue)
        {
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        var initialSize = source.CanSeek ? (int)(source.Length - source.Position) : MinReadChunk;
        var rented = BufferPool.Rent(Math.Max(initialSize, 1));
        try
        {
            var length = ReadAll(source, ref rented);
            return TryDecode(rented.AsSpan(0, length), out rgba, out info, out error);
        }
        finally
        {
            BufferPool.Return(rented);
        }
    }

    /// <summary>编码所需的最大字节上界；格式未实现编码方向时返回 0。</summary>
    public static int GetMaxEncodedSize(int width, int height, ImageFormat format, EncodeOptions? options)
    {
        _ = options;
        if (!ImageLimits.IsValid(width, height) || !IsEncodeSupported(format)) return 0;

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
            _ => 0,
        };
    }

    /// <summary>编码到调用方缓冲；目标不足时返回 false + BufferTooSmall，并写所需字节数（FR-E-04）。</summary>
    public static bool TryEncode(ReadOnlySpan<byte> rgba, int width, int height, int sourceStride, ImageFormat format, EncodeOptions? options, Span<byte> destination, out int bytesWritten, out EncodeError error)
    {
        bytesWritten = 0;
        error = EncodeError.None;

        if (width <= 0 || height <= 0 || sourceStride < width * 4)
        {
            error = EncodeError.InvalidArgument;
            return false;
        }

        if (!ImageLimits.IsValid(width, height))
        {
            error = EncodeError.DimensionTooLarge;
            return false;
        }

        switch (format)
        {
            case ImageFormat.Jpeg:
                if (options is not (null or JpegEncodeOptions))
                {
                    error = EncodeError.InvalidArgument;
                    return false;
                }

                return JpegCodec.TryEncode(rgba, width, height, sourceStride, (JpegEncodeOptions?)options ?? new JpegEncodeOptions(), destination, out bytesWritten, out error);

            case ImageFormat.Png:
                if (options is not (null or PngEncodeOptions))
                {
                    error = EncodeError.InvalidArgument;
                    return false;
                }

                return PngCodec.TryEncode(rgba, width, height, sourceStride, (PngEncodeOptions?)options ?? new PngEncodeOptions(), destination, out bytesWritten, out error);

            case ImageFormat.Qoi:
                if (options is not (null or QoiEncodeOptions))
                {
                    error = EncodeError.InvalidArgument;
                    return false;
                }

                return QoiCodec.TryEncode(rgba, width, height, sourceStride, destination, out bytesWritten, out error);

            case ImageFormat.Pbm:
                if (options is not (null or PbmEncodeOptions))
                {
                    error = EncodeError.InvalidArgument;
                    return false;
                }

                return PbmCodec.TryEncode(rgba, width, height, sourceStride, (PbmEncodeOptions?)options ?? new PbmEncodeOptions(), destination, out bytesWritten, out error);

            case ImageFormat.Bmp:
                if (options is not (null or BmpEncodeOptions))
                {
                    error = EncodeError.InvalidArgument;
                    return false;
                }

                return BmpCodec.TryEncode(rgba, width, height, sourceStride, (BmpEncodeOptions?)options ?? new BmpEncodeOptions(), destination, out bytesWritten, out error);

            case ImageFormat.Tga:
                if (options is not (null or TgaEncodeOptions))
                {
                    error = EncodeError.InvalidArgument;
                    return false;
                }

                return TgaCodec.TryEncode(rgba, width, height, sourceStride, (TgaEncodeOptions?)options ?? new TgaEncodeOptions(), destination, out bytesWritten, out error);

            case ImageFormat.Gif:
                if (options is not (null or GifEncodeOptions))
                {
                    error = EncodeError.InvalidArgument;
                    return false;
                }

                return GifCodec.TryEncode(rgba, width, height, sourceStride, (GifEncodeOptions?)options ?? new GifEncodeOptions(), destination, out bytesWritten, out error);

            case ImageFormat.Tiff:
                if (options is not (null or TiffEncodeOptions))
                {
                    error = EncodeError.InvalidArgument;
                    return false;
                }

                return TiffCodec.TryEncode(rgba, width, height, sourceStride, (TiffEncodeOptions?)options ?? new TiffEncodeOptions(), destination, out bytesWritten, out error);

            case ImageFormat.Webp:
                if (options is not (null or WebpEncodeOptions))
                {
                    error = EncodeError.InvalidArgument;
                    return false;
                }

                return WebpCodec.TryEncode(rgba, width, height, sourceStride, (WebpEncodeOptions?)options ?? new WebpEncodeOptions(), destination, out bytesWritten, out error);

            default:
                error = EncodeError.UnsupportedFormat;
                return false;
        }
    }

    /// <summary>
    /// 编码到流（薄适配）：按 <see cref="GetMaxEncodedSize"/> 租借缓冲、编码一次，再整体写入流。
    /// </summary>
    /// <remarks>
    /// 非零拷贝：产物多一次整体写出，且不支持"目标不足即返回所需大小"的两段式（流无法回退）；
    /// 编码失败时流不被写入。流须可写，否则按编程错误抛异常（架构第 8 节）。
    /// </remarks>
    public static bool TryEncode(ReadOnlySpan<byte> rgba, int width, int height, int sourceStride, ImageFormat format, EncodeOptions? options, Stream destination, out int bytesWritten, out EncodeError error)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (!destination.CanWrite) throw new ArgumentException("流必须可写。", nameof(destination));

        bytesWritten = 0;
        error = EncodeError.None;

        // 参数非法时 GetMaxEncodedSize 返回 0；仍租 1 字节交给跨度入口，由它给出准确的错误码。
        var buffer = BufferPool.Rent(Math.Max(GetMaxEncodedSize(width, height, format, options), 1));
        try
        {
            if (!TryEncode(rgba, width, height, sourceStride, format, options, buffer, out bytesWritten, out error)) return false;
            destination.Write(buffer, 0, bytesWritten);
            return true;
        }
        finally
        {
            BufferPool.Return(buffer);
        }
    }

    /// <summary>非可寻址流的起始租借大小（ADR-003 小缓冲档，命中 ArrayPool 的分档）。</summary>
    private const int MinReadChunk = 64 * 1024;

    /// <summary>把流从当前位置读到 <paramref name="buffer"/>；不足时倍增换租，返回实际字节数。</summary>
    private static int ReadAll(Stream source, ref byte[] buffer)
    {
        var length = 0;
        while (true)
        {
            if (length == buffer.Length)
            {
                if (buffer.Length >= int.MaxValue) throw new InvalidOperationException("流长度超过 2 GB 上限。");

                var grown = BufferPool.Rent((int)Math.Min((long)buffer.Length * 2, int.MaxValue));
                buffer.AsSpan(0, length).CopyTo(grown);
                BufferPool.Return(buffer);
                buffer = grown;
            }

            var read = source.Read(buffer, length, buffer.Length - length);
            if (read <= 0) return length;
            length += read;
        }
    }
}

/// <summary>
/// 能力声明表：9 格式 × 2 方向。与 docs/format-scope.md 第 2 节逐格核对，
/// 核对记录在 ADR-007「能力声明表」一节。
/// </summary>
internal static class CapabilityMatrix
{
    public static bool IsDecodeSupported(ImageFormat format) => format switch
    {
        ImageFormat.Jpeg => true,
        ImageFormat.Png => true,
        ImageFormat.Gif => true,
        ImageFormat.Bmp => true,
        ImageFormat.Tiff => true,
        ImageFormat.Webp => true,
        ImageFormat.Qoi => true,
        ImageFormat.Tga => true,
        ImageFormat.Pbm => true,
        _ => false,
    };

    public static bool IsEncodeSupported(ImageFormat format) => format switch
    {
        ImageFormat.Jpeg => true,
        ImageFormat.Png => true,
        ImageFormat.Gif => true,
        ImageFormat.Bmp => true,
        ImageFormat.Tiff => true,
        // WebP 有损编码首版不做（D-07），无损编码在范围内，因此方向整体计为支持。
        ImageFormat.Webp => true,
        ImageFormat.Qoi => true,
        ImageFormat.Tga => true,
        ImageFormat.Pbm => true,
        _ => false,
    };
}
