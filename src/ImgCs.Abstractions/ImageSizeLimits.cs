namespace ImgCs;

/// <summary>
/// 全库图像尺寸上限的单一事实源（与 perf-budgets.md 第 1 节一致）。
/// 解码、编码与图像处理层共用同一组常量，避免各处私有限值漂移。
/// internal：ADR-011 已裁决删除公开 `ImageLimits`（配置对象）。本类型是无状态常量容器，
/// 不构成公开配置面，经 InternalsVisibleTo 对协作程序集开放。
/// 命名不用 ImageLimits：api-surface 门禁按类型名拦截（ADR-021「已内联，不得恢复」），
/// 换名既满足 O-08 的单一事实源目标，又不动该门禁规则。
/// </summary>
internal static class ImageSizeLimits
{
    /// <summary>单边最大像素数。</summary>
    internal const int MaxEdge = 65535;

    /// <summary>单图最大像素总数（宽 × 高）。</summary>
    internal const long MaxPixels = 100_000_000;

    /// <summary>
    /// 放宽后的绝对像素上限（ADR-035）：显式开启 <see cref="DecodeOptions.AllowAboveDefaultPixels"/> 时可取。
    /// 受 .NET 单数组 2 GB 约束（五亿像素 × 4 字节），超过需分段缓冲，本轮不做。
    /// </summary>
    internal const long AbsoluteMaxPixels = 500_000_000;

    /// <summary>尺寸是否同时满足边长与像素总量上限。</summary>
    internal static bool IsValid(int width, int height) =>
        width > 0 && height > 0 &&
        width <= MaxEdge && height <= MaxEdge &&
        (long)width * height <= MaxPixels;

    /// <summary>
    /// 放宽后的绝对上限（ADR-035，IR-15）：解码侧解析器用它兜底，默认一亿上限由
    /// <see cref="DecodeOptions.IsValid"/> 在门面判定；编码侧仍用 <see cref="IsValid"/>。
    /// </summary>
    internal static bool IsValidAboveDefault(int width, int height) =>
        width > 0 && height > 0 && width <= MaxEdge && height <= MaxEdge && (long)width * height <= AbsoluteMaxPixels;
}
