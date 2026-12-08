namespace ImgCs.Core.Animation;

/// <summary>
/// 帧差计算（ADR-035，IR-08）：比较两帧整画布 RGBA8，返回变化矩形（含两端）。
/// 三格式动画编码共用；无变化返回 false，调用方写最小占位帧。
/// </summary>
internal static class FrameDiff
{
    /// <summary>比较相邻帧，返回变化区域；像素完全相同返回 false 且 <paramref name="rect"/> 为 default。</summary>
    public static bool TryGetChangedRect(
        ReadOnlySpan<byte> previous,
        ReadOnlySpan<byte> current,
        int width,
        int height,
        out (int X, int Y, int Width, int Height) rect)
    {
        rect = default;
        var minX = width;
        var minY = height;
        var maxX = -1;
        var maxY = -1;

        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width * 4;
            for (var x = 0; x < width; x++)
            {
                var offset = rowOffset + x * 4;
                if (ReadUInt32(previous, offset) == ReadUInt32(current, offset)) continue;

                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }
        }

        if (maxX < 0) return false;

        rect = (minX, minY, maxX - minX + 1, maxY - minY + 1);
        return true;
    }

    /// <summary>把画布中的矩形区域复制到紧凑缓冲（stride = rectWidth × 4）。</summary>
    public static void CopyRect(
        ReadOnlySpan<byte> canvas,
        int canvasWidth,
        int x,
        int y,
        int rectWidth,
        int rectHeight,
        Span<byte> destination)
    {
        var rowBytes = rectWidth * 4;
        for (var row = 0; row < rectHeight; row++)
        {
            var sourceOffset = ((y + row) * canvasWidth + x) * 4;
            canvas.Slice(sourceOffset, rowBytes).CopyTo(destination.Slice(row * rowBytes, rowBytes));
        }
    }

    private static uint ReadUInt32(ReadOnlySpan<byte> data, int offset) =>
        (uint)(data[offset] | data[offset + 1] << 8 | data[offset + 2] << 16 | data[offset + 3] << 24);
}
