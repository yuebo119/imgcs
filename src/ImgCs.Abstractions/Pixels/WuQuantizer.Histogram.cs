// Wu 量化直方图累积（file-size 门禁拆分）：透明像素跳过与全透明回退。
namespace ImgCs.Primitives.Pixels;

internal static partial class WuQuantizer
{
    private static void AccumulateHistogram(
        ReadOnlySpan<byte> rgba, int width, int height, int stride,
        long[] weights, long[] momentsRed, long[] momentsGreen, long[] momentsBlue)
    {
        var hasOpaquePixel = false;
        for (var y = 0; y < height; y++)
        {
            var row = rgba.Slice(y * stride, width * 4);
            for (var x = 0; x < width; x++)
            {
                var o = x * 4;
                // 审计修复（2026-12-14）：全透明像素的 RGB 通常是零或残留值，进直方图会
                // 挤占有效颜色。直方图阶段跳过（索引映射仍按原像素计算，alpha 由调用方保留）。
                if (row[o + 3] == 0) continue;

                hasOpaquePixel = true;
                Accumulate(row, o, weights, momentsRed, momentsGreen, momentsBlue);
            }
        }

        // 全透明图（合法用例）：回退按 RGB 建直方图，产单色调色板，alpha 仍由调用方保留。
        if (!hasOpaquePixel)
        {
            for (var y = 0; y < height; y++)
            {
                var row = rgba.Slice(y * stride, width * 4);
                for (var x = 0; x < width; x++) Accumulate(row, x * 4, weights, momentsRed, momentsGreen, momentsBlue);
            }
        }
    }

    /// <summary>累积表索引 0 是边界行，故桶坐标 +1 写入（经典 Wu 实现的约定）。</summary>
    private static void Accumulate(ReadOnlySpan<byte> row, int o, long[] weights, long[] mr, long[] mg, long[] mb)
    {
        var index = GetIndex((row[o] >> IndexShift) + 1, (row[o + 1] >> IndexShift) + 1, (row[o + 2] >> IndexShift) + 1);
        weights[index]++;
        mr[index] += row[o];
        mg[index] += row[o + 1];
        mb[index] += row[o + 2];
    }
}
