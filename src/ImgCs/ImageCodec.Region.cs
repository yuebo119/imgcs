namespace ImgCs;

public static partial class ImageCodec
{
    /// <summary>
    /// 解码后按 <paramref name="region"/> 输出子区域，布局由 <see cref="DecodeOptions.PixelFormat"/> 决定。
    /// 当前为整图解码后裁剪：所有格式都是顺序解码，逐格式跳过行解码留待后续（ADR-016 之外）。
    /// </summary>
    public static bool TryDecodeRegion(
        ReadOnlySpan<byte> data,
        in PixelRegion region,
        Span<byte> destination,
        int destinationStride,
        out ImageInfo info,
        out DecodeError error,
        in DecodeOptions options = default)
    {
        info = default;
        if (!TryDecode(data, out var full, out var sourceInfo, out error, options)) return false;
        info = sourceInfo;

        if (region.X < 0 || region.Y < 0 || region.Width <= 0 || region.Height <= 0 ||
            (long)region.X + region.Width > sourceInfo.Width ||
            (long)region.Y + region.Height > sourceInfo.Height)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        var bytesPerPixel = GetBytesPerPixel(options.PixelFormat);
        var required = (long)destinationStride * (region.Height - 1) + (long)region.Width * bytesPerPixel;
        if (destinationStride < region.Width * bytesPerPixel || destination.Length < required)
        {
            error = DecodeError.DestinationTooSmall;
            return false;
        }

        var sourceStride = sourceInfo.Width * bytesPerPixel;
        var copyBytes = region.Width * bytesPerPixel;
        for (var row = 0; row < region.Height; row++)
        {
            full.AsSpan((region.Y + row) * sourceStride + region.X * bytesPerPixel, copyBytes)
                .CopyTo(destination.Slice(row * destinationStride, copyBytes));
        }

        error = DecodeError.None;
        return true;
    }
}