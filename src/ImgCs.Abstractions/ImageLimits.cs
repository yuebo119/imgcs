namespace ImgCs;

/// <summary>
/// 尺寸上限（perf-budgets.md 第 1 节）：边长 ≤ 65535 且像素总数 ≤ 1 亿，两者同时生效。
/// </summary>
internal static class ImageLimits
{
    /// <summary>单边最大像素数。</summary>
    public const int MaxEdge = 65535;

    /// <summary>单图最大像素总数。</summary>
    public const long MaxPixels = 100_000_000;

    /// <summary>尺寸是否在允许范围内。</summary>
    public static bool IsValid(int width, int height) =>
        width > 0 && height > 0 &&
        width <= MaxEdge && height <= MaxEdge &&
        (long)width * height <= MaxPixels;
}
