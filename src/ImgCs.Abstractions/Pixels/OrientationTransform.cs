namespace ImgCs.Primitives.Pixels;

/// <summary>
/// EXIF Orientation 像素变换（ADR-018）。按 EXIF 2.32 §4.6.4.1.4 的 8 种取值重排像素。
/// <para>
/// 语义（源图坐标 (x,y)，宽 W 高 H）：
/// 1 正常；2 水平镜像；3 旋转 180°；4 垂直镜像；
/// 5 转置（沿主对角线）；6 顺时针 90°；7 反转置（沿副对角线）；8 逆时针 90°。
/// </para>
/// <para>
/// 5..8 输出宽高互换。输入输出必须是独立缓冲：case 2/3/4 原地写会先写后读破坏未读数据，禁止原地调用。
/// </para>
/// </summary>
internal static class OrientationTransform
{
    /// <summary>该 Orientation 下输出尺寸是否宽高互换。</summary>
    public static bool SwapsAxes(int orientation) => orientation is 5 or 6 or 7 or 8;

    /// <summary>
    /// 把 <paramref name="source"/> 按 <paramref name="orientation"/> 重排到 <paramref name="destination"/>。
    /// 两者像素布局与 bpp 相同；源尺寸 W×H，目标尺寸按 <see cref="SwapsAxes"/> 决定。
    /// </summary>
    public static void Apply(
        ReadOnlySpan<byte> source,
        int sourceStride,
        Span<byte> destination,
        int destinationStride,
        int width,
        int height,
        int bytesPerPixel,
        int orientation)
    {
        // 审计修复（2026-12-14，E-6）：orientation 1 与非法值也按"写满目标"契约整行拷贝；
        // 旧实现直接返回，调用方若按注释的免零初始化约定使用会拿到未初始化缓冲。
        if (orientation is < 2 or > 8)
        {
            for (var y = 0; y < height; y++)
            {
                source.Slice(y * sourceStride, width * bytesPerPixel)
                    .CopyTo(destination.Slice(y * destinationStride, width * bytesPerPixel));
            }

            return;
        }

        var swaps = SwapsAxes(orientation);
        var destinationWidth = swaps ? height : width;
        var destinationHeight = swaps ? width : height;

        // T-F20：2/3/4 的映射在行内是仿射的，去掉每像素一次 Map 分派。
        // 4 是整行搬运（每行一次 CopyTo）；2/3 逐像素逆序（原地安全：从左到右读写两端，未读到的源槽尚未被覆盖）。
        switch (orientation)
        {
            case 2:
                for (var y = 0; y < height; y++)
                {
                    var sourceRow = source.Slice(y * sourceStride, width * bytesPerPixel);
                    var destinationRow = destination.Slice(y * destinationStride, width * bytesPerPixel);
                    for (var x = 0; x < width; x++)
                    {
                        sourceRow.Slice((width - 1 - x) * bytesPerPixel, bytesPerPixel)
                            .CopyTo(destinationRow.Slice(x * bytesPerPixel, bytesPerPixel));
                    }
                }

                return;

            case 3:
                for (var y = 0; y < height; y++)
                {
                    var sourceRow = source.Slice((height - 1 - y) * sourceStride, width * bytesPerPixel);
                    var destinationRow = destination.Slice(y * destinationStride, width * bytesPerPixel);
                    for (var x = 0; x < width; x++)
                    {
                        sourceRow.Slice((width - 1 - x) * bytesPerPixel, bytesPerPixel)
                            .CopyTo(destinationRow.Slice(x * bytesPerPixel, bytesPerPixel));
                    }
                }

                return;

            case 4:
                for (var y = 0; y < height; y++)
                {
                    source.Slice((height - 1 - y) * sourceStride, width * bytesPerPixel)
                        .CopyTo(destination.Slice(y * destinationStride, width * bytesPerPixel));
                }

                return;
        }

        // T-F20：5..8 的块转置形态已证伪（`--kernel orientation`：块式 10.94 ms 对逐像素
        // 2.97 ms，0.27×），根因是块缓冲多一次往返且每像素仍有方向分支；保留逐像素路径。
        for (var y = 0; y < destinationHeight; y++)
        {
            var destinationRow = destination.Slice(y * destinationStride, destinationWidth * bytesPerPixel);
            for (var x = 0; x < destinationWidth; x++)
            {
                Map(orientation, x, y, width, height, out var sourceX, out var sourceY);
                var sourceOffset = sourceY * sourceStride + sourceX * bytesPerPixel;
                var destinationOffset = x * bytesPerPixel;
                source.Slice(sourceOffset, bytesPerPixel).CopyTo(destinationRow.Slice(destinationOffset, bytesPerPixel));
            }
        }
    }

    /// <summary>
    /// 目标坐标 → 源坐标。EXIF 定义的是「源如何摆正」，因此这里是其逆映射：
    /// 例如 Orientation=6 表示「源需顺时针转 90° 才正」，故目标 (x,y) 取自源 (y, H-1-x) 的转置关系。
    /// </summary>
    private static void Map(int orientation, int x, int y, int width, int height, out int sourceX, out int sourceY)
    {
        switch (orientation)
        {
            case 2: // 水平镜像
                sourceX = width - 1 - x;
                sourceY = y;
                break;
            case 3: // 旋转 180°
                sourceX = width - 1 - x;
                sourceY = height - 1 - y;
                break;
            case 4: // 垂直镜像
                sourceX = x;
                sourceY = height - 1 - y;
                break;
            case 5: // 转置
                sourceX = y;
                sourceY = x;
                break;
            case 6: // 顺时针 90°
                sourceX = y;
                sourceY = height - 1 - x;
                break;
            case 7: // 反转置
                sourceX = width - 1 - y;
                sourceY = height - 1 - x;
                break;
            case 8: // 逆时针 90°
                sourceX = width - 1 - y;
                sourceY = x;
                break;
            default:
                sourceX = x;
                sourceY = y;
                break;
        }
    }
}
