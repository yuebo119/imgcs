namespace ImgCs.Core;

/// <summary>编码源 RGBA8 缓冲的统一参数与容量校验。</summary>
internal static class SourceGuard
{
    public static bool Ensure(ReadOnlySpan<byte> source, int stride, int width, int height, out EncodeError error)
    {
        if (width <= 0 || height <= 0 || (long)stride < (long)width * 4)
        {
            error = EncodeError.InvalidArgument;
            return false;
        }

        var required = (long)stride * (height - 1) + (long)width * 4;
        if (source.Length < required)
        {
            error = EncodeError.InvalidArgument;
            return false;
        }

        error = EncodeError.None;
        return true;
    }
}
