// VP8L 距离码坐标表：码 1..120 是平面邻域坐标，>120 为线性距离（code - 120）。
// 解码端用它把码映射到扫描序距离，编码端用它的逆映射给近距匹配选短码。
namespace ImgCs.Codecs.Webp;

internal static class Vp8lDistance
{
    /// <summary>120 个 (x, y) 坐标，索引 i 对应的距离码为 i + 1。</summary>
    public static readonly (int X, int Y)[] Coordinates =
    [
        (0, 1), (1, 0), (1, 1), (-1, 1), (0, 2), (2, 0), (1, 2), (-1, 2), (2, 1), (-2, 1), (2, 2), (-2, 2),
        (0, 3), (3, 0), (1, 3), (-1, 3), (3, 1), (-3, 1), (2, 3), (-2, 3), (3, 2), (-3, 2), (0, 4), (4, 0),
        (1, 4), (-1, 4), (4, 1), (-4, 1), (3, 3), (-3, 3), (2, 4), (-2, 4), (4, 2), (-4, 2), (0, 5), (3, 4),
        (-3, 4), (4, 3), (-4, 3), (5, 0), (1, 5), (-1, 5), (5, 1), (-5, 1), (2, 5), (-2, 5), (5, 2), (-5, 2),
        (4, 4), (-4, 4), (3, 5), (-3, 5), (5, 3), (-5, 3), (0, 6), (6, 0), (1, 6), (-1, 6), (6, 1), (-6, 1),
        (2, 6), (-2, 6), (6, 2), (-6, 2), (4, 5), (-4, 5), (5, 4), (-5, 4), (3, 6), (-3, 6), (6, 3), (-6, 3),
        (0, 7), (7, 0), (1, 7), (-1, 7), (5, 5), (-5, 5), (7, 1), (-7, 1), (4, 6), (-4, 6), (6, 4), (-6, 4),
        (2, 7), (-2, 7), (7, 2), (-7, 2), (3, 7), (-3, 7), (7, 3), (-7, 3), (5, 6), (-5, 6), (6, 5), (-6, 5),
        (8, 0), (4, 7), (-4, 7), (7, 4), (-7, 4), (8, 1), (8, 2), (6, 6), (-6, 6), (8, 3), (5, 7), (-5, 7),
        (7, 5), (-7, 5), (8, 4), (6, 7), (-6, 7), (7, 6), (-7, 6), (8, 5), (7, 7), (-7, 7), (8, 6), (8, 7),
    ];

    /// <summary>距离码 → 扫描序距离（码 ≤120 走坐标，&gt;120 走线性）。</summary>
    public static int MapDistance(int distanceCode, int width)
    {
        int distance;
        if (distanceCode > 120)
        {
            distance = distanceCode - 120;
        }
        else
        {
            var (x, y) = Coordinates[distanceCode - 1];
            distance = x + (y * width);
        }

        return distance < 1 ? 1 : distance;
    }

    /// <summary>扫描序距离 → 距离码的倒排表（只收录坐标表能精确表示的距离）。</summary>
    public static Dictionary<int, int> BuildLookup(int width)
    {
        var map = new Dictionary<int, int>(Coordinates.Length);
        for (var i = 0; i < Coordinates.Length; i++)
        {
            var (x, y) = Coordinates[i];
            var distance = x + (y * width);
            if (distance >= 1) map.TryAdd(distance, i + 1);
        }

        return map;
    }
}
