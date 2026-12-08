namespace ImgCs.Core;

/// <summary>编码源缓冲的统一参数与容量校验。默认按 RGBA8（每像素 4 字节）；PNG 16 位源按实际布局传入 bpp。</summary>
internal static class SourceGuard
{
    public static bool Ensure(ReadOnlySpan<byte> source, int stride, int width, int height, out EncodeError error, int bytesPerPixel = 4)
    {
        if (width <= 0 || height <= 0 || bytesPerPixel <= 0 || (long)stride < (long)width * bytesPerPixel)
        {
            error = EncodeError.InvalidArgument;
            return false;
        }

        var required = (long)stride * (height - 1) + (long)width * bytesPerPixel;
        if (source.Length < required)
        {
            error = EncodeError.InvalidArgument;
            return false;
        }

        error = EncodeError.None;
        return true;
    }
}
