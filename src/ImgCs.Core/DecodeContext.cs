namespace ImgCs.Core;

/// <summary>
/// 解码入口的只读限界快照。不持有 options 对象，不含 Span，便于在格式入口间按值传递。
/// </summary>
internal readonly struct DecodeContext
{
    public readonly int MaxEdge;
    public readonly long MaxPixels;
    public readonly long MaxInputBytes;

    private DecodeContext(int maxEdge, long maxPixels, long maxInputBytes)
    {
        MaxEdge = maxEdge;
        MaxPixels = maxPixels;
        MaxInputBytes = maxInputBytes;
    }

    public static DecodeContext From(DecodeOptions? options)
    {
        var limits = (options ?? DecodeOptions.Default).Limits;
        return new DecodeContext(limits.MaxEdge, limits.MaxPixels, limits.MaxInputBytes);
    }

    public bool IsValid(int width, int height) =>
        width > 0 && height > 0 &&
        width <= MaxEdge && height <= MaxEdge &&
        (long)width * height <= MaxPixels;

    public bool IsInputLengthValid(int length) => length >= 0 && length <= MaxInputBytes;
}
