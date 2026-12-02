namespace ImgCs.Core;

/// <summary>
/// 目标缓冲容量校验（跨格式共享，C-11 下沉 Core）。
///
/// 判据：末行只需 <c>width*bpp</c> 字节（不含 stride 填充），因此整帧所需为
/// <c>(long)stride*(height-1) + width*bpp</c>；stride 不足或缓冲不够返回
/// <see cref="DecodeError.DestinationTooSmall"/>。所有解码入口共用本实现
/// （ADR-022 决策 2），门面与格式项目内不得再现同类判据。
/// </summary>
internal static class DestinationGuard
{
    /// <summary>校验 RGBA8 解码目标缓冲（每像素 4 字节）。</summary>
    public static bool Ensure(ReadOnlySpan<byte> destination, int stride, int width, int height, out DecodeError error) =>
        Ensure(destination, stride, width, height, bytesPerPixel: 4, out error);

    /// <summary>按目标每像素字节数校验解码目标缓冲。</summary>
    public static bool Ensure(ReadOnlySpan<byte> destination, int stride, int width, int height, int bytesPerPixel, out DecodeError error)
    {
        var required = (long)stride * (height - 1) + (long)width * bytesPerPixel;
        if (stride < width * bytesPerPixel || destination.Length < required)
        {
            error = DecodeError.DestinationTooSmall;
            return false;
        }

        error = DecodeError.None;
        return true;
    }
}
