namespace ImgCs;

/// <summary>
/// <see cref="PixelFormat"/> 的字节度量。实现在 Abstractions 内，解码门面与图像处理层
/// （Imaging 只引用 Abstractions）共用同一份推导，不存在两份 switch（ADR-027）。
/// </summary>
public static class PixelFormatExtensions
{
    /// <summary>每像素字节数。未定义枚举值返回 0；位深为该值乘 8。</summary>
    public static int GetBytesPerPixel(this PixelFormat format) => format switch
    {
        PixelFormat.Rgba32 or PixelFormat.Bgra32 => 4,
        PixelFormat.Rgb24 or PixelFormat.Bgr24 => 3,
        PixelFormat.Gray8 => 1,
        PixelFormat.Rgba64 => 8,
        PixelFormat.Rgb48 => 6,
        PixelFormat.Gray16 => 2,
        _ => 0,
    };
}
