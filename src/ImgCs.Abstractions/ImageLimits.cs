namespace ImgCs;

/// <summary>
/// 全库图像尺寸上限的单一事实源（与 perf-budgets.md 第 1 节一致）。
/// 解码、编码与图像处理层共用同一组常量，避免各处私有限值漂移。
/// </summary>
public static class ImageLimits
{
    /// <summary>单边最大像素数。</summary>
    public const int MaxEdge = 65535;

    /// <summary>单图最大像素总数（宽 × 高）。</summary>
    public const long MaxPixels = 100_000_000;

    /// <summary>尺寸是否同时满足边长与像素总量上限。</summary>
    public static bool IsValid(int width, int height) =>
        width > 0 && height > 0 &&
        width <= MaxEdge && height <= MaxEdge &&
        (long)width * height <= MaxPixels;
}
