using ImgCs.Codecs.Icon;
using ImgCs.Codecs.Png;
using ImgCs.Core;
using ImgCs.Primitives.Memory;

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
        var info = new ImageInfo(format, entry.Width, entry.Height, bitsPerChannel: 8, hasAlpha: true, isInterlaced: false,
            orientation: 1, hasIccProfile: false, isGrayscale: false, isLossless: true, frameCount: 1);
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

    /// <summary>多尺寸 ICO 编码：每个目标尺寸一帧，全部写成 PNG 条目。</summary>
    public static bool TryEncodeIco(ReadOnlySpan<IconFrame> frames, Span<byte> destination, out int bytesWritten, out EncodeError error)
        => TryEncodeIconFrames(frames, isCursor: false, destination, out bytesWritten, out error);

    /// <summary>多尺寸 CUR 编码：每帧带自己的热点。</summary>
    public static bool TryEncodeCur(ReadOnlySpan<IconFrame> frames, Span<byte> destination, out int bytesWritten, out EncodeError error)
        => TryEncodeIconFrames(frames, isCursor: true, destination, out bytesWritten, out error);

    /// <summary>
    /// 多尺寸图标编码的最大字节上界；格式非 ICO/CUR 返回 0。
    /// 帧数或帧尺寸非法时抛 <see cref="ArgumentOutOfRangeException"/>（与单图上界入口一致）。
    /// </summary>
    public static int GetMaxEncodedSize(ReadOnlySpan<IconFrame> frames, ImageFormat format)
    {
        if (format is not (ImageFormat.Ico or ImageFormat.Cur)) return 0;
        if (frames.Length is < 1 or > 256)
        {
            throw new ArgumentOutOfRangeException(nameof(frames), "ICO/CUR 帧数必须在 1 到 256 之间。");
        }

        var isCursor = format == ImageFormat.Cur;
        long total = 6 + 16L * frames.Length;
        foreach (var frame in frames)
        {
            if (!IsValidIconFrame(in frame, isCursor))
            {
                throw new ArgumentOutOfRangeException(nameof(frames), $"帧尺寸或 stride 非法：{frame.Width}x{frame.Height}，stride {frame.Stride}。");
            }

            total += PngCodec.GetMaxEncodedSize(frame.Width, frame.Height);
        }

        if (total > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(frames), "帧总字节上界超过 int 范围。");
        }

        return (int)total;
    }

    private static bool TryEncodeIconFrames(
        ReadOnlySpan<IconFrame> frames,
        bool isCursor,
        Span<byte> destination,
        out int bytesWritten,
        out EncodeError error)
    {
        bytesWritten = 0;
        if (frames.Length is < 1 or > 256)
        {
            error = EncodeError.InvalidArgument;
            return false;
        }

        var encoded = new IconEncodedFrame[frames.Length];
        var buffers = new byte[frames.Length][];
        var total = 6L + 16L * frames.Length;
        try
        {
            for (var i = 0; i < frames.Length; i++)
            {
                var frame = frames[i];
                if (!IsValidIconFrame(in frame, isCursor))
                {
                    error = EncodeError.InvalidArgument;
                    return false;
                }

                var bound = PngCodec.GetMaxEncodedSize(frame.Width, frame.Height);
                var buffer = BufferPool.Rent(bound, out var view);
                buffers[i] = buffer;
                var pngRequest = new EncodeRequest<PngEncodeOptions>(
                    new PixelSource(frame.Pixels.Span, frame.Width, frame.Height, frame.Stride),
                    view,
                    PngEncodeOptions.Default);
                if (!PngCodec.TryEncode(in pngRequest, out var pngResult))
                {
                    error = pngResult.Error;
                    return false;
                }

                encoded[i] = new IconEncodedFrame(buffer, pngResult.BytesWrittenOrRequired, frame.Width, frame.Height, frame.HotspotX, frame.HotspotY);
                total += pngResult.BytesWrittenOrRequired;
                if (total > int.MaxValue)
                {
                    error = EncodeError.DimensionTooLarge;
                    return false;
                }
            }

            return IconEncoder.TryWriteMulti(encoded, isCursor, destination, out bytesWritten, out error);
        }
        finally
        {
            for (var i = 0; i < buffers.Length; i++)
            {
                if (buffers[i] is not null)
                {
                    BufferPool.Return(buffers[i]);
                }
            }
        }
    }

    /// <summary>
    /// 图标源校验（单图与多帧共用）：宽高上限、stride 下界、数据长度、CUR 热点范围。
    /// 不在这里校验时，源长度不足会由 PngCodec 内部的 Slice 抛异常，与「可恢复失败返回 InvalidArgument」不一致。
    /// </summary>
    private static bool IsValidIconSource(
        ReadOnlySpan<byte> pixels,
        int width,
        int height,
        int stride,
        int hotspotX,
        int hotspotY,
        bool isCursor,
        PixelFormat sourceFormat = PixelFormat.Rgba32)
    {
        if (width is < 1 or > MaxIconEdge || height is < 1 or > MaxIconEdge)
        {
            return false;
        }

        // TP03：与文档承诺对齐——合法源布局为 RGBA/BGRA（4）、RGB/BGR（3）、Gray8（1）；
        // stride 下界按布局 bpp 判定，16 位布局不被图标编码接受（归一化层拒绝）。
        var bpp = sourceFormat switch
        {
            PixelFormat.Rgba32 or PixelFormat.Bgra32 => 4,
            PixelFormat.Rgb24 or PixelFormat.Bgr24 => 3,
            PixelFormat.Gray8 => 1,
            _ => 0,
        };
        if (bpp == 0 || stride < width * bpp)
        {
            return false;
        }

        var required = (long)stride * (height - 1) + width * (long)bpp;
        if (pixels.Length < required)
        {
            return false;
        }

        if (isCursor && (hotspotX < 0 || hotspotX >= width ||
                         hotspotY < 0 || hotspotY >= height))
        {
            return false;
        }

        return true;
    }

    private static bool IsValidIconFrame(in IconFrame frame, bool isCursor) =>
        IsValidIconSource(frame.Pixels.Span, frame.Width, frame.Height, frame.Stride, frame.HotspotX, frame.HotspotY, isCursor);

    private static int GetMaxIconEncodedSize(int width, int height)
    {
        // 上界入口单语义（A-1）：0 只表示「格式无编码方向」。ICO/CUR 的 256 是格式自身上限，
        // 与全库尺寸上限同类，按非法尺寸抛，与多帧上界入口一致。
        if (width is < 1 or > MaxIconEdge || height is < 1 or > MaxIconEdge)
        {
            throw new ArgumentOutOfRangeException(
                nameof(width),
                $"ICO/CUR 尺寸必须在 1 到 {MaxIconEdge} 之间：{width}x{height}。");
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
        out EncodeError error,
        PixelFormat sourceFormat = PixelFormat.Rgba32)
    {
        bytesWritten = 0;
        if (!IsValidIconSource(rgba, width, height, sourceStride, hotspotX, hotspotY, isCursor, sourceFormat))
        {
            error = EncodeError.InvalidArgument;
            return false;
        }

        using var source = NormalizeSource(rgba, width, height, sourceStride, sourceFormat);
        if (!source.Ok)
        {
            error = EncodeError.InvalidArgument;
            return false;
        }

        var bound = PngCodec.GetMaxEncodedSize(width, height);
        var scratch = BufferPool.Rent(bound, out var pngView);
        try
        {
            var pngRequest = new EncodeRequest<PngEncodeOptions>(
                new PixelSource(source.Pixels, width, height, source.Stride),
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
