// GIF 帧画布辅助（file-size 门禁拆分）：矩形填充、交错行序、调色板查表构建。
namespace ImgCs.Codecs.Gif;

internal static partial class GifFrameReader
{
    /// <summary>矩形填充为给定 RGBA（0 表示透明黑）。背景色按逻辑屏幕背景索引取全局调色板。</summary>
    private static void FillRect(byte[] canvas, int canvasWidth, int canvasHeight, int left, int top, int width, int height, uint rgba)
    {
        var x0 = Math.Max(0, left);
        var y0 = Math.Max(0, top);
        var x1 = Math.Min(canvasWidth, left + width);
        var y1 = Math.Min(canvasHeight, top + height);
        if (x1 <= x0 || y1 <= y0) return;

        if (rgba == 0)
        {
            for (var y = y0; y < y1; y++)
            {
                canvas.AsSpan(y * canvasWidth * 4 + x0 * 4, (x1 - x0) * 4).Clear();
            }

            return;
        }

        var rowPixels = x1 - x0;
        var rowStart = y0 * canvasWidth + x0;
        var rowSpan = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(canvas.AsSpan());
        for (var y = y0; y < y1; y++)
        {
            rowSpan.Slice(rowStart, rowPixels).Fill(rgba);
            rowStart += canvasWidth;
        }
    }

    private static int[] BuildInterlacedRows(int height)
    {
        var rows = new int[height];
        var index = 0;
        // GIF 交错：4 个 pass，起始行与步长分别为 (0,8)、(4,8)、(2,4)、(1,2)
        foreach (var (start, step) in new[] { (0, 8), (4, 8), (2, 4), (1, 2) })
        {
            for (var y = start; y < height; y += step) rows[index++] = y;
        }

        return rows;
    }

    private static uint[] BuildPaletteTable(byte[] palette)
    {
        var table = new uint[256];
        var entries = palette.Length / 3;
        for (var i = 0; i < entries; i++)
        {
            // 小端 RGBA 布局：R 在最低字节。
            table[i] = (uint)(palette[i * 3] | (palette[i * 3 + 1] << 8) | (palette[i * 3 + 2] << 16) | (255u << 24));
        }

        return table;
    }
}
