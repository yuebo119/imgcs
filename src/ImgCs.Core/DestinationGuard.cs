namespace ImgCs.Core;

/// <summary>
/// 目标缓冲容量校验（跨格式共享，C-11 下沉 Core）。
///
/// 判据与各格式原有内联块逐字一致：末行只需 <c>width*4</c> 字节（不含 stride 填充），
/// 因此整帧所需为 <c>(long)stride*(height-1) + width*4</c>；stride 不足或缓冲不够返回
/// <see cref="DecodeError.DestinationTooSmall"/>。成功时不改写 error 以外的状态。
/// </summary>
internal static class DestinationGuard
{
    /// <summary>校验解码目标缓冲；不足时返回 false 并写 <see cref="DecodeError.DestinationTooSmall"/>。</summary>
    public static bool Ensure(ReadOnlySpan<byte> destination, int stride, int width, int height, out DecodeError error)
    {
        var required = (long)stride * (height - 1) + width * 4L;
        if (stride < width * 4 || destination.Length < required)
        {
            error = DecodeError.DestinationTooSmall;
            return false;
        }

        error = DecodeError.None;
        return true;
    }
}
