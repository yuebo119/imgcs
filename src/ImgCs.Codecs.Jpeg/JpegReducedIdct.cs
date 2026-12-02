// 缩减 IDCT（ADR-020）：N×N 逆变换，N ∈ {2, 4}。
// 只使用块的左上 N×N 低频系数，等价于「解码到 1/(8/N) 尺寸」。
// 按 ADR-005 用 Q14 定点矩阵而非浮点，保证跨平台逐字节确定。
using System.Runtime.CompilerServices;

namespace ImgCs.Codecs.Jpeg;

internal static class JpegReducedIdct
{
    /// <summary>矩阵定点位数。N=4 时 Q14 的乘累加上界约 6.6e7，在 int32 内。</summary>
    private const int MatrixBits = 14;

    private const int MatrixScale = 1 << MatrixBits;

    /// <summary>IDCT 的 level shift（T.81 规定输出加 128 再 clamp 到 0..255）。</summary>
    private const int LevelShift = 128;

    /// <summary>N=2 的定点矩阵：行主序，<c>matrix[x * 2 + u]</c>。</summary>
    private static readonly int[] Matrix2 = BuildMatrix(2);

    /// <summary>N=4 的定点矩阵：行主序，<c>matrix[y * 4 + v]</c>。</summary>
    private static readonly int[] Matrix4 = BuildMatrix(4);

    /// <summary>
    /// 把左上 <paramref name="size"/>×<paramref name="size"/> 个系数做 N×N IDCT，
    /// 输出 <paramref name="size"/>×<paramref name="size"/> 个像素写入目标行。
    /// <paramref name="coefficients"/> 是自然序（行主序 8×8）的反量化系数。
    /// </summary>
    public static void Transform(
        int size,
        ReadOnlySpan<int> coefficients,
        Span<byte> destination,
        int destinationOffset,
        int stride)
    {
        switch (size)
        {
            case 2:
                Transform2(coefficients, destination, destinationOffset, stride);
                break;
            case 4:
                Transform4(coefficients, destination, destinationOffset, stride);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(size), "缩减 IDCT 只支持 2 与 4");
        }
    }

    /// <summary>2×2 IDCT：系数取 8×8 块的 (0,0)(0,1)(1,0)(1,1)。</summary>
    private static void Transform2(ReadOnlySpan<int> c, Span<byte> destination, int offset, int stride)
    {
        var m = Matrix2;

        // 行变换：tmp[v][x] = sum_u c[v][u] * M[x][u]，右移到临时缓冲
        Span<int> temp = stackalloc int[4];
        for (var v = 0; v < 2; v++)
        {
            var rowBase = v * 8;
            for (var x = 0; x < 2; x++)
            {
                var sum = c[rowBase] * m[x * 2] + c[rowBase + 1] * m[x * 2 + 1];
                temp[v * 2 + x] = Descale(sum, MatrixBits);
            }
        }

        // 列变换：out[y][x] = sum_v tmp[v][x] * M[y][v]
        for (var y = 0; y < 2; y++)
        {
            var destinationRow = destination.Slice(offset + y * stride, 2);
            for (var x = 0; x < 2; x++)
            {
                var sum = temp[x] * m[y * 2] + temp[2 + x] * m[y * 2 + 1];
                var value = Descale(sum, MatrixBits) + LevelShift;
                destinationRow[x] = value <= 0 ? (byte)0 : value >= 255 ? (byte)255 : (byte)value;
            }
        }
    }

    /// <summary>4×4 IDCT：系数取 8×8 块的左上 4×4。</summary>
    private static void Transform4(ReadOnlySpan<int> c, Span<byte> destination, int offset, int stride)
    {
        var m = Matrix4;

        Span<int> temp = stackalloc int[16];
        for (var v = 0; v < 4; v++)
        {
            var rowBase = v * 8;
            for (var x = 0; x < 4; x++)
            {
                var sum = 0;
                for (var u = 0; u < 4; u++)
                {
                    sum += c[rowBase + u] * m[x * 4 + u];
                }

                temp[v * 4 + x] = Descale(sum, MatrixBits);
            }
        }

        for (var y = 0; y < 4; y++)
        {
            var destinationRow = destination.Slice(offset + y * stride, 4);
            for (var x = 0; x < 4; x++)
            {
                var sum = 0;
                for (var v = 0; v < 4; v++)
                {
                    sum += temp[v * 4 + x] * m[y * 4 + v];
                }

                var value = Descale(sum, MatrixBits) + LevelShift;
                destinationRow[x] = value <= 0 ? (byte)0 : value >= 255 ? (byte)255 : (byte)value;
            }
        }
    }

    /// <summary>四舍五入右移。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Descale(int value, int bits) => (value + (1 << (bits - 1))) >> bits;

    /// <summary>
    /// N×N IDCT 的矩阵：<c>M[x][u] = k · C(u) · cos((2x+1)uπ / 2N)</c>，<c>C(0) = 1/√2</c>，
    /// 其余为 1。
    /// <para>
    /// 归一化 <c>k = √(2/8) = 0.5</c> 与 N <b>无关</b>，这是关键：缩放后的每个输出像素
    /// 语义上始终是「原 8×8 尺度上的平均值」，所以 DC-only 输出必须恒为 DC/8，
    /// 与整图路径和 1/8 路径一致。若写成 √(2/N)，N=4 时 DC-only 得 DC/2（放大 4 倍），
    /// 像素整体偏移后被 clamp 掉，表现为与全解结果的相关性骤降。
    /// 该恒等式由 JpegScaledDecodeTests 的 DC-only 用例锁定。
    /// </para>
    /// </summary>
    private static int[] BuildMatrix(int n)
    {
        var matrix = new int[n * n];
        var norm = Math.Sqrt(2.0 / 8.0);
        for (var x = 0; x < n; x++)
        {
            for (var u = 0; u < n; u++)
            {
                var cu = u == 0 ? 1.0 / Math.Sqrt(2.0) : 1.0;
                var value = norm * cu * Math.Cos((2 * x + 1) * u * Math.PI / (2.0 * n));
                matrix[x * n + u] = (int)Math.Round(value * MatrixScale);
            }
        }

        return matrix;
    }
}
