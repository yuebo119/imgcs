namespace ImgCs;

/// <summary>
/// 解码错误的分类判据，供调用方按类别决定重试策略，不必自己写 switch。
/// 分类与判定表见 docs/architecture.md 第 12 节。
/// </summary>
public static class DecodeErrorExtensions
{
    /// <summary>
    /// 是否属于输入错误：数据本身有问题（魔数不符、提前结束、内容非法），
    /// 修正或更换输入后重试有意义。<see cref="DecodeError.Truncated"/> 与
    /// <see cref="DecodeError.Incomplete"/> 均归此类。
    /// </summary>
    public static bool IsInputError(this DecodeError error) =>
        error is DecodeError.InvalidSignature
            or DecodeError.Truncated
            or DecodeError.InvalidData
            or DecodeError.Incomplete;

    /// <summary>
    /// 是否属于资源错误：尺寸超过限额或目标缓冲不足，需要调整限额/缓冲后重试，
    /// 与输入内容无关。
    /// </summary>
    public static bool IsResourceError(this DecodeError error) =>
        error is DecodeError.DimensionTooLarge
            or DecodeError.DestinationTooSmall;
}
