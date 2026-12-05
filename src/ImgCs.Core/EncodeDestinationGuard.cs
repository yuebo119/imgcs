namespace ImgCs.Core;

/// <summary>
/// 编码目标容量判据（B-5，与解码侧 <see cref="DestinationGuard"/> 对称）。
/// 入口层与「先写内部缓冲再转移」的分支统一走本判据：不足时回填实际所需长度并返回
/// <see cref="EncodeError.DestinationTooSmall"/>（ADR-027 §2.1 的回填契约）。
/// 熵编码器内部的逐块流边界检查（TGA 游程、VP8/VP8L 块写出）不属于入口判据，保留在各自内核。
/// </summary>
internal static class EncodeDestinationGuard
{
    /// <summary>
    /// 校验目标容量。<paramref name="required"/> 必须是实际所需长度（不是上界）：
    /// 不足时回填该值，成功时同样回填，调用方无需再算一次。
    /// </summary>
    public static bool Ensure(Span<byte> destination, int required, out int bytesWritten, out EncodeError error)
    {
        if (destination.Length < required)
        {
            bytesWritten = required;
            error = EncodeError.DestinationTooSmall;
            return false;
        }

        bytesWritten = required;
        error = EncodeError.None;
        return true;
    }
}
