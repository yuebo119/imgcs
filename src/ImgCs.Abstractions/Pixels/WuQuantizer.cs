// ADR-017：随原语层迁至 ImgCs.Primitives，供 Imaging 与 PNG 编码器共用（C-11 禁止 Codecs 互引）。
namespace ImgCs.Primitives.Pixels;

/// <summary>量化结果状态（原语层内部枚举，成像层与 PNG 各自映射到自己的错误码）。</summary>
internal enum QuantizeStatus
{
    Ok = 0,
    InvalidArgument = 1,
    DestinationTooSmall = 2,
}

/// <summary>量化输出：调色板（每 3 字节一色）与逐像素索引。</summary>
internal readonly struct QuantizedImage
{
    public QuantizedImage(byte[] palette, byte[] indices, int colorCount)
    {
        Palette = palette;
        Indices = indices;
        ColorCount = colorCount;
    }

    public byte[] Palette { get; }

    public byte[] Indices { get; }

    public int ColorCount { get; }
}

/// <summary>
/// Wu 颜色量化（正交二分贪心，经典 Wu 1991 形态）+ Floyd-Steinberg 抖动。
/// 与 GIF 编解码内的中位切分量化相互独立，不改动其产物；供 Imaging 与 PNG 有损调色板共用（C-11 下沉 Core）。
/// 直方图为 5-5-5 网格（每轴 32 桶），累积表边长 33，体盒边界为半开区间 [R0, R1)。
/// </summary>
internal static class WuQuantizer
{
    private const int IndexBits = 5;
    private const int IndexShift = 8 - IndexBits;
    private const int SideSize = (1 << IndexBits) + 1;
    private const int MaxSideIndex = 1 << IndexBits;

    private readonly struct Box
    {
        public Box(int r0, int r1, int g0, int g1, int b0, int b1)
        {
            R0 = r0;
            R1 = r1;
            G0 = g0;
            G1 = g1;
            B0 = b0;
            B1 = b1;
        }

        public int R0 { get; }
        public int R1 { get; }
        public int G0 { get; }
        public int G1 { get; }
        public int B0 { get; }
        public int B1 { get; }
    }

    public static QuantizeStatus Build(ReadOnlySpan<byte> rgba, int width, int height, int stride, int maxColors, bool dither, out QuantizedImage result)
    {
        result = default;
        if (width <= 0 || height <= 0 || stride < width * 4 || maxColors is < 2 or > 256)
        {
            return QuantizeStatus.InvalidArgument;
        }

        var required = (long)stride * (height - 1) + (long)width * 4;
        if (rgba.Length < required)
        {
            return QuantizeStatus.DestinationTooSmall;
        }

        var tableSize = SideSize * SideSize * SideSize;
        var weights = new long[tableSize];
        var momentsRed = new long[tableSize];
        var momentsGreen = new long[tableSize];
        var momentsBlue = new long[tableSize];

        for (var y = 0; y < height; y++)
        {
            var row = rgba.Slice(y * stride, width * 4);
            for (var x = 0; x < width; x++)
            {
                var o = x * 4;
                // 累积表索引 0 是边界行，故桶坐标 +1 写入（经典 Wu 实现的约定）。
                var r = (row[o] >> IndexShift) + 1;
                var g = (row[o + 1] >> IndexShift) + 1;
                var b = (row[o + 2] >> IndexShift) + 1;
                var index = GetIndex(r, g, b);
                weights[index]++;
                momentsRed[index] += row[o];
                momentsGreen[index] += row[o + 1];
                momentsBlue[index] += row[o + 2];
            }
        }

        // 三维前缀和：vwt[i,j,k] 为体积 [0,i) × [0,j) × [0,k) 的累加值。
        BuildCumulative(weights, momentsRed, momentsGreen, momentsBlue);

        var whole = new Box(0, MaxSideIndex, 0, MaxSideIndex, 0, MaxSideIndex);
        if (Volume(weights, whole) == 0)
        {
            return QuantizeStatus.InvalidArgument;
        }

        var cubes = new Box[256];
        var variances = new double[256];
        cubes[0] = whole;
        variances[0] = Variance(momentsRed, momentsGreen, momentsBlue, weights, whole);
        var colorCount = 1;
        for (var i = 1; i < maxColors; i++)
        {
            // 每次切分「当前方差最大」的盒子，而不是刚创建的那个（链式切分会让盒子形状失衡）。
            var target = -1;
            var best = 0.0;
            for (var c = 0; c < colorCount; c++)
            {
                if (variances[c] <= best) continue;
                best = variances[c];
                target = c;
            }

            if (target < 0) break;
            if (!Cut(weights, momentsRed, momentsGreen, momentsBlue, cubes, target, out var created)) break;

            cubes[colorCount] = created;
            variances[target] = Variance(momentsRed, momentsGreen, momentsBlue, weights, cubes[target]);
            variances[colorCount] = Variance(momentsRed, momentsGreen, momentsBlue, weights, created);
            colorCount++;
        }

        var palette = new byte[colorCount * 3];
        for (var i = 0; i < colorCount; i++)
        {
            Mark(weights, momentsRed, momentsGreen, momentsBlue, cubes[i], palette, i * 3);
        }

        var indices = new byte[width * height];
        if (dither)
        {
            Dither(rgba, width, height, stride, palette, colorCount, indices);
        }
        else
        {
            for (var y = 0; y < height; y++)
            {
                var row = rgba.Slice(y * stride, width * 4);
                for (var x = 0; x < width; x++)
                {
                    var o = x * 4;
                    indices[y * width + x] = Nearest(palette, colorCount, row[o], row[o + 1], row[o + 2]);
                }
            }
        }

        result = new QuantizedImage(palette, indices, colorCount);
        return QuantizeStatus.Ok;
    }

    /// <summary>三维前缀和：每个单元累加前向邻域（容斥公式）。</summary>
    private static void BuildCumulative(long[] weights, long[] mr, long[] mg, long[] mb)
    {
        for (var r = 1; r < SideSize; r++)
        {
            for (var g = 1; g < SideSize; g++)
            {
                for (var b = 1; b < SideSize; b++)
                {
                    var index = GetIndex(r, g, b);
                    var minusR = GetIndex(r - 1, g, b);
                    var minusG = GetIndex(r, g - 1, b);
                    var minusB = GetIndex(r, g, b - 1);
                    var plusRG = GetIndex(r - 1, g - 1, b);
                    var plusRB = GetIndex(r - 1, g, b - 1);
                    var plusGB = GetIndex(r, g - 1, b - 1);
                    var minusRGB = GetIndex(r - 1, g - 1, b - 1);
                    weights[index] += weights[minusR] + weights[minusG] + weights[minusB]
                        - weights[plusRG] - weights[plusRB] - weights[plusGB] + weights[minusRGB];
                    mr[index] += mr[minusR] + mr[minusG] + mr[minusB] - mr[plusRG] - mr[plusRB] - mr[plusGB] + mr[minusRGB];
                    mg[index] += mg[minusR] + mg[minusG] + mg[minusB] - mg[plusRG] - mg[plusRB] - mg[plusGB] + mg[minusRGB];
                    mb[index] += mb[minusR] + mb[minusG] + mb[minusB] - mb[plusRG] - mb[plusRB] - mb[plusGB] + mb[minusRGB];
                }
            }
        }
    }

    /// <summary>盒内方差（各通道二阶矩偏离均值的平方和），用作切分优先级。</summary>
    private static double Variance(long[] mr, long[] mg, long[] mb, long[] weights, Box cube)
    {
        var weight = Volume(weights, cube);
        if (weight == 0) return 0;
        var r = Volume(mr, cube);
        var g = Volume(mg, cube);
        var b = Volume(mb, cube);
        var variance = (double)r * r + (double)g * g + (double)b * b;
        return variance / weight;
    }

    private static bool Cut(long[] weights, long[] mr, long[] mg, long[] mb, Box[] cubes, int source, out Box created)
    {
        var cube = cubes[source];
        var wholeR = Volume(mr, cube);
        var wholeG = Volume(mg, cube);
        var wholeB = Volume(mb, cube);
        var wholeW = Volume(weights, cube);

        var direction = 0;
        var cut = 0;
        var max = 0.0;
        Maximize(weights, mr, mg, mb, cube, 0, wholeR, wholeG, wholeB, wholeW, ref max, ref cut, ref direction);
        Maximize(weights, mr, mg, mb, cube, 1, wholeR, wholeG, wholeB, wholeW, ref max, ref cut, ref direction);
        Maximize(weights, mr, mg, mb, cube, 2, wholeR, wholeG, wholeB, wholeW, ref max, ref cut, ref direction);
        if (max <= 0)
        {
            created = default;
            return false;
        }

        created = direction switch
        {
            0 => new Box(cut, cube.R1, cube.G0, cube.G1, cube.B0, cube.B1),
            1 => new Box(cube.R0, cube.R1, cut, cube.G1, cube.B0, cube.B1),
            _ => new Box(cube.R0, cube.R1, cube.G0, cube.G1, cut, cube.B1),
        };
        cubes[source] = direction switch
        {
            0 => new Box(cube.R0, cut, cube.G0, cube.G1, cube.B0, cube.B1),
            1 => new Box(cube.R0, cube.R1, cube.G0, cut, cube.B0, cube.B1),
            _ => new Box(cube.R0, cube.R1, cube.G0, cube.G1, cube.B0, cut),
        };
        return true;
    }

    private static void Maximize(
        long[] weights, long[] mr, long[] mg, long[] mb, Box cube, int direction,
        long wholeR, long wholeG, long wholeB, long wholeW,
        ref double max, ref int cut, ref int bestDirection)
    {
        var bottomR = Bottom(mr, cube, direction);
        var bottomG = Bottom(mg, cube, direction);
        var bottomB = Bottom(mb, cube, direction);
        var bottomW = Bottom(weights, cube, direction);

        var first = direction switch { 0 => cube.R0, 1 => cube.G0, _ => cube.B0 };
        var last = direction switch { 0 => cube.R1, 1 => cube.G1, _ => cube.B1 };
        // 切点 cut 表示「左半 [first, cut)、右半 [cut, last)」，须两侧都非空，故 cut ∈ (first, last)。
        for (var i = first + 1; i < last; i++)
        {
            var halfR = Top(mr, cube, direction, i) - bottomR;
            var halfG = Top(mg, cube, direction, i) - bottomG;
            var halfB = Top(mb, cube, direction, i) - bottomB;
            var halfW = Top(weights, cube, direction, i) - bottomW;
            if (halfW == 0) continue;

            var temp = ((double)halfR * halfR + (double)halfG * halfG + (double)halfB * halfB) / halfW;

            var restR = wholeR - halfR;
            var restG = wholeG - halfG;
            var restB = wholeB - halfB;
            var restW = wholeW - halfW;
            if (restW == 0) continue;

            temp += ((double)restR * restR + (double)restG * restG + (double)restB * restB) / restW;
            if (temp <= max) continue;
            max = temp;
            cut = i;
            bestDirection = direction;
        }
    }

    private static void Mark(long[] weights, long[] mr, long[] mg, long[] mb, Box cube, byte[] palette, int offset)
    {
        var weight = Volume(weights, cube);
        if (weight == 0)
        {
            palette[offset] = 0;
            palette[offset + 1] = 0;
            palette[offset + 2] = 0;
            return;
        }

        palette[offset] = (byte)Math.Clamp(Volume(mr, cube) / weight, 0, 255);
        palette[offset + 1] = (byte)Math.Clamp(Volume(mg, cube) / weight, 0, 255);
        palette[offset + 2] = (byte)Math.Clamp(Volume(mb, cube) / weight, 0, 255);
    }

    private static long Volume(long[] moment, Box cube) =>
        moment[GetIndex(cube.R1, cube.G1, cube.B1)]
        - moment[GetIndex(cube.R1, cube.G1, cube.B0)]
        - moment[GetIndex(cube.R1, cube.G0, cube.B1)]
        + moment[GetIndex(cube.R1, cube.G0, cube.B0)]
        - moment[GetIndex(cube.R0, cube.G1, cube.B1)]
        + moment[GetIndex(cube.R0, cube.G1, cube.B0)]
        + moment[GetIndex(cube.R0, cube.G0, cube.B1)]
        - moment[GetIndex(cube.R0, cube.G0, cube.B0)];

    /// <summary>盒底贡献：沿切分轴从 0 到盒起点之前的那段体积，用于把前缀差还原成盒内区间。</summary>
    private static long Bottom(long[] moment, Box cube, int direction) => direction switch
    {
        0 => moment[GetIndex(cube.R0, cube.G1, cube.B1)]
            - moment[GetIndex(cube.R0, cube.G1, cube.B0)]
            - moment[GetIndex(cube.R0, cube.G0, cube.B1)]
            + moment[GetIndex(cube.R0, cube.G0, cube.B0)],
        1 => moment[GetIndex(cube.R1, cube.G0, cube.B1)]
            - moment[GetIndex(cube.R1, cube.G0, cube.B0)]
            - moment[GetIndex(cube.R0, cube.G0, cube.B1)]
            + moment[GetIndex(cube.R0, cube.G0, cube.B0)],
        _ => moment[GetIndex(cube.R1, cube.G1, cube.B0)]
            - moment[GetIndex(cube.R1, cube.G0, cube.B0)]
            - moment[GetIndex(cube.R0, cube.G1, cube.B0)]
            + moment[GetIndex(cube.R0, cube.G0, cube.B0)],
    };

    private static long Top(long[] moment, Box cube, int direction, int position) => direction switch
    {
        0 => moment[GetIndex(position, cube.G1, cube.B1)]
            - moment[GetIndex(position, cube.G1, cube.B0)]
            - moment[GetIndex(position, cube.G0, cube.B1)]
            + moment[GetIndex(position, cube.G0, cube.B0)],
        1 => moment[GetIndex(cube.R1, position, cube.B1)]
            - moment[GetIndex(cube.R1, position, cube.B0)]
            - moment[GetIndex(cube.R0, position, cube.B1)]
            + moment[GetIndex(cube.R0, position, cube.B0)],
        _ => moment[GetIndex(cube.R1, cube.G1, position)]
            - moment[GetIndex(cube.R1, cube.G0, position)]
            - moment[GetIndex(cube.R0, cube.G1, position)]
            + moment[GetIndex(cube.R0, cube.G0, position)],
    };

    /// <summary>Floyd-Steinberg 误差扩散，只保留本行与下一行的误差（不分配整帧浮点缓冲）。</summary>
    private static void Dither(ReadOnlySpan<byte> rgba, int width, int height, int stride, byte[] palette, int colorCount, Span<byte> indices)
    {
        var current = new float[width * 3];
        var nextRow = new float[width * 3];
        for (var y = 0; y < height; y++)
        {
            Array.Clear(nextRow);
            var row = rgba.Slice(y * stride, width * 4);
            for (var x = 0; x < width; x++)
            {
                var o = x * 4;
                var r = Math.Clamp(row[o] + current[x * 3], 0, 255);
                var g = Math.Clamp(row[o + 1] + current[x * 3 + 1], 0, 255);
                var b = Math.Clamp(row[o + 2] + current[x * 3 + 2], 0, 255);
                var index = Nearest(palette, colorCount, (byte)r, (byte)g, (byte)b);
                indices[y * width + x] = index;

                var p = index * 3;
                var er = r - palette[p];
                var eg = g - palette[p + 1];
                var eb = b - palette[p + 2];

                if (x + 1 < width)
                {
                    current[(x + 1) * 3] += er * 7 / 16;
                    current[(x + 1) * 3 + 1] += eg * 7 / 16;
                    current[(x + 1) * 3 + 2] += eb * 7 / 16;
                }

                if (y + 1 >= height) continue;
                if (x > 0)
                {
                    nextRow[(x - 1) * 3] += er * 3 / 16;
                    nextRow[(x - 1) * 3 + 1] += eg * 3 / 16;
                    nextRow[(x - 1) * 3 + 2] += eb * 3 / 16;
                }

                nextRow[x * 3] += er * 5 / 16;
                nextRow[x * 3 + 1] += eg * 5 / 16;
                nextRow[x * 3 + 2] += eb * 5 / 16;
                if (x + 1 < width)
                {
                    nextRow[(x + 1) * 3] += er / 16;
                    nextRow[(x + 1) * 3 + 1] += eg / 16;
                    nextRow[(x + 1) * 3 + 2] += eb / 16;
                }
            }

            (current, nextRow) = (nextRow, current);
        }
    }

    private static byte Nearest(byte[] palette, int colorCount, int r, int g, int b)
    {
        var best = 0;
        var bestDistance = int.MaxValue;
        for (var i = 0; i < colorCount; i++)
        {
            var p = i * 3;
            var dr = r - palette[p];
            var dg = g - palette[p + 1];
            var db = b - palette[p + 2];
            var distance = dr * dr + dg * dg + db * db;
            if (distance >= bestDistance) continue;
            bestDistance = distance;
            best = i;
        }

        return (byte)best;
    }

    /// <summary>累积表按 33 边长索引（含边界行），故用乘加而非位运算。</summary>
    private static int GetIndex(int r, int g, int b) => (r * SideSize + g) * SideSize + b;
}
