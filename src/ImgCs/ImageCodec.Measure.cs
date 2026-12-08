// 精确编码大小测量（ADR-035，IR-22）：用 1 字节探测目标跑一遍完整编码，
// 读容量不足时回填的实际所需字节数。不产生产物分配（内部缓冲走池）。
namespace ImgCs;

public static partial class ImageCodec
{
    /// <summary>
    /// 测量编码产物大小，不写调用方产物。走完整编码路径，返回值与 <c>TryEncode*</c> 的
    /// <c>bytesWritten</c> 逐格式一致；编码失败（参数或格式不支持）返回 false 并给出错误。
    /// 选项固定为各格式默认值；需要自定义质量时用对应 <c>TryEncode*</c> 的容量回填。
    /// </summary>
    public static bool TryMeasureEncodedSize(
        ReadOnlySpan<byte> rgba,
        int width,
        int height,
        int sourceStride,
        ImageFormat format,
        out int encodedSize,
        out EncodeError error,
        PixelFormat sourceFormat = PixelFormat.Rgba32)
    {
        encodedSize = 0;
        Span<byte> probe = stackalloc byte[1];
        var ok = format switch
        {
            ImageFormat.Jpeg => TryEncodeJpeg(rgba, width, height, sourceStride, JpegEncodeOptions.Default, probe, out encodedSize, out error, sourceFormat),
            ImageFormat.Png => TryEncodePng(rgba, width, height, sourceStride, PngEncodeOptions.Default, probe, out encodedSize, out error, sourceFormat),
            ImageFormat.Gif => TryEncodeGif(rgba, width, height, sourceStride, GifEncodeOptions.Default, probe, out encodedSize, out error, sourceFormat),
            ImageFormat.Bmp => TryEncodeBmp(rgba, width, height, sourceStride, BmpEncodeOptions.Default, probe, out encodedSize, out error, sourceFormat),
            ImageFormat.Tiff => TryEncodeTiff(rgba, width, height, sourceStride, TiffEncodeOptions.Default, probe, out encodedSize, out error, sourceFormat),
            ImageFormat.Tga => TryEncodeTga(rgba, width, height, sourceStride, TgaEncodeOptions.Default, probe, out encodedSize, out error, sourceFormat),
            ImageFormat.Pbm => TryEncodePbm(rgba, width, height, sourceStride, PbmEncodeOptions.Default, probe, out encodedSize, out error, sourceFormat),
            ImageFormat.Qoi => TryEncodeQoi(rgba, width, height, sourceStride, probe, out encodedSize, out error, sourceFormat),
            ImageFormat.Webp => TryEncodeWebp(rgba, width, height, sourceStride, probe, out encodedSize, out error, sourceFormat),
            ImageFormat.Ico => TryEncodeIco(rgba, width, height, sourceStride, probe, out encodedSize, out error, sourceFormat),
            ImageFormat.Cur => TryEncodeCur(rgba, width, height, sourceStride, CurEncodeOptions.Default, probe, out encodedSize, out error, sourceFormat),
            _ => FailMeasure(out error),
        };

        // 1 字节探测目标必然不足：DestinationTooSmall + 回填值是正常结果，视为测量成功。
        return ok || error == EncodeError.DestinationTooSmall;
    }

    private static bool FailMeasure(out EncodeError error)
    {
        error = EncodeError.InvalidArgument;
        return false;
    }
}
