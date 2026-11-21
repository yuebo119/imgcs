// 8×8 正向 DCT（T.81 A.3 变换式）：与 IDCT 相同的定点矩阵，两级 32/64 位累加，单次舍入后量化。
namespace ImgCs.Codecs.Jpeg.Kernels;

internal static class ForwardDct
{
    private const long Round = 1L << 33;
    private const int Shift = 34;

    internal static readonly int[] Matrix =
    [
        46341, 64277, 60547, 54491, 46341, 36410, 25080, 12785,
        46341, 54491, 25080, -12785, -46341, -64277, -60547, -36410,
        46341, 36410, -25080, -64277, -46341, 12785, 60547, 54491,
        46341, 12785, -60547, -36410, 46341, 54491, -25080, -64277,
        46341, -12785, -60547, 36410, 46341, -54491, -25080, 64277,
        46341, -36410, -25080, 64277, -46341, -12785, 60547, -54491,
        46341, -54491, 25080, 12785, -46341, 64277, -60547, 36410,
        46341, -64277, 60547, -54491, 46341, -36410, 25080, -12785,
    ];

    internal static readonly byte[] NaturalToZigZag = BuildNaturalToZigZag();

    private static byte[] BuildNaturalToZigZag()
    {
        var map = new byte[64];
        for (var zigzag = 0; zigzag < 64; zigzag++) map[ZigZag.ToNatural[zigzag]] = (byte)zigzag;
        return map;
    }

    /// <summary>
    /// 计算 DCT 并按 zigzag 顺序的量化表量化，结果写回 <paramref name="block"/>（自然顺序，量化后的整数）。
    /// </summary>
    /// <summary>生产入口：Vector256 路径（内核沙盒 3.86× 于标量），标量保留为正确性基准。</summary>
    public static void Transform(int[] block, int[] scratch, byte[] quantZigZag) =>
        TransformInt32Shared(block, scratch, quantZigZag);

    /// <summary>标量路径：正确性基准，输出与 Vector256 逐字节一致。</summary>
    public static void TransformScalar(int[] block, int[] scratch, byte[] quantZigZag)
    {
        // 一级：按行做 8 点变换，结果 T[y][u]。累加器按 u 分组，矩阵行连续访存。
        Span<int> accumulators = stackalloc int[8];
        for (var y = 0; y < 8; y++)
        {
            var rowBase = y * 8;
            accumulators.Clear();
            for (var x = 0; x < 8; x++)
            {
                var value = block[rowBase + x];
                var matrixRow = x * 8;
                for (var u = 0; u < 8; u++) accumulators[u] += value * Matrix[matrixRow + u];
            }

            for (var u = 0; u < 8; u++) scratch[rowBase + u] = accumulators[u];
        }

        // 二级：按列收敛并一次舍入，随后量化。同一 v 下 8 个 u 各自累加，scratch 连续访存。
        Span<long> sums = stackalloc long[8];
        for (var v = 0; v < 8; v++)
        {
            sums.Clear();
            for (var y = 0; y < 8; y++)
            {
                var factor = (long)Matrix[y * 8 + v];
                var scratchRow = y * 8;
                for (var u = 0; u < 8; u++) sums[u] += scratch[scratchRow + u] * factor;
            }

            var outputRow = v * 8;
            for (var u = 0; u < 8; u++)
            {
                var coefficient = (int)RoundShift(sums[u]);
                var quant = quantZigZag[NaturalToZigZag[outputRow + u]];
                block[outputRow + u] = SkipQuantize ? coefficient : Quantize(coefficient, quant);
            }
        }
    }

    /// <summary>Vector256 路径：第一遍按 u 八通道并行（int32 安全），第二遍宽化到 int64 后累加。</summary>
    /// <summary>诊断：一趟 / 二趟 / 量化提取三段的累计 tick。</summary>
    internal static long Pass1Ticks;

    internal static long Pass2Ticks;

    internal static long QuantTicks;

    internal static bool Profile;

    public static void TransformVector256(int[] block, int[] scratch, byte[] quantZigZag)
    {
        var profile = Profile;
        long t0 = profile ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        Span<int> lanes = stackalloc int[8];
        Span<long> sums = stackalloc long[8];
        Span<long> lowLanes = stackalloc long[4];
        Span<long> highLanes = stackalloc long[4];
        // 一级：累加器是 8 个 u 的向量，每个 x 取矩阵的连续 8 项
        for (var y = 0; y < 8; y++)
        {
            var rowBase = y * 8;
            var accumulators = System.Runtime.Intrinsics.Vector256<int>.Zero;
            for (var x = 0; x < 8; x++)
            {
                var value = System.Runtime.Intrinsics.Vector256.Create(block[rowBase + x]);
                var matrixRow = System.Runtime.Intrinsics.Vector256.Create<int>(Matrix.AsSpan(x * 8, 8));
                accumulators = System.Runtime.Intrinsics.Vector256.Add(accumulators, System.Runtime.Intrinsics.Vector256.Multiply(value, matrixRow));
            }

            System.Runtime.Intrinsics.Vector256.StoreUnsafe(accumulators, ref System.Runtime.InteropServices.MemoryMarshal.GetReference(lanes));
            for (var u = 0; u < 8; u++) scratch[rowBase + u] = lanes[u];
        }

        if (profile)
        {
            var t1 = System.Diagnostics.Stopwatch.GetTimestamp();
            Pass1Ticks += t1 - t0;
            t0 = t1;
        }

        // 二级：按 v 逐列，8 个 u 分两个 int64 向量累加
        for (var v = 0; v < 8; v++)
        {
            var lowSum = System.Runtime.Intrinsics.Vector256<long>.Zero;
            var highSum = System.Runtime.Intrinsics.Vector256<long>.Zero;
            for (var y = 0; y < 8; y++)
            {
                var row = System.Runtime.Intrinsics.Vector256.Create<int>(scratch.AsSpan(y * 8, 8));
                var factor = System.Runtime.Intrinsics.Vector256.Create((long)Matrix[y * 8 + v]);
                lowSum = System.Runtime.Intrinsics.Vector256.Add(lowSum, System.Runtime.Intrinsics.Vector256.Multiply(System.Runtime.Intrinsics.Vector256.WidenLower(row), factor));
                highSum = System.Runtime.Intrinsics.Vector256.Add(highSum, System.Runtime.Intrinsics.Vector256.Multiply(System.Runtime.Intrinsics.Vector256.WidenUpper(row), factor));
            }

            System.Runtime.Intrinsics.Vector256.StoreUnsafe(lowSum, ref System.Runtime.InteropServices.MemoryMarshal.GetReference(lowLanes));
            System.Runtime.Intrinsics.Vector256.StoreUnsafe(highSum, ref System.Runtime.InteropServices.MemoryMarshal.GetReference(highLanes));
            for (var i = 0; i < 4; i++)
            {
                sums[i] = lowLanes[i];
                sums[4 + i] = highLanes[i];
            }

            if (profile && v == 7)
            {
                var t2 = System.Diagnostics.Stopwatch.GetTimestamp();
                Pass2Ticks += t2 - t0;
                t0 = t2;
            }

            var outputRow = v * 8;
            for (var u = 0; u < 8; u++)
            {
                var coefficient = (int)RoundShift(sums[u]);
                var quant = quantZigZag[NaturalToZigZag[outputRow + u]];
                block[outputRow + u] = SkipQuantize ? coefficient : Quantize(coefficient, quant);
            }
        }

        if (profile) QuantTicks += System.Diagnostics.Stopwatch.GetTimestamp() - t0;
    }

    /// <summary>
    /// 候选：两趟都用 int32，无转置。一趟后右移 14 位把量级压回 int32 安全区，
    /// 二趟与一趟同构（按行广播 × 矩阵行累加，输出即结果行），末移位 20 位。
    /// </summary>
    public static void TransformInt32Shared(int[] block, int[] scratch, byte[] quantZigZag)
    {
        Span<int> lanes = stackalloc int[8];

        for (var y = 0; y < 8; y++)
        {
            var rowBase = y * 8;
            var acc = System.Runtime.Intrinsics.Vector256<int>.Zero;
            for (var x = 0; x < 8; x++)
            {
                var value = System.Runtime.Intrinsics.Vector256.Create(block[rowBase + x]);
                var matrixRow = System.Runtime.Intrinsics.Vector256.Create<int>(Matrix.AsSpan(x * 8, 8));
                acc = System.Runtime.Intrinsics.Vector256.Add(acc, System.Runtime.Intrinsics.Vector256.Multiply(value, matrixRow));
            }

            System.Runtime.Intrinsics.Vector256.StoreUnsafe(acc, ref System.Runtime.InteropServices.MemoryMarshal.GetReference(lanes));
            for (var u = 0; u < 8; u++)
            {
                var value = lanes[u];
                scratch[rowBase + u] = (value + (1 << 13)) >> 14;
            }
        }

        // 二趟：对每个 v，acc[u] += scratch[y][u] * Matrix[y][v]，y 遍历；输出即第 v 行
        for (var v = 0; v < 8; v++)
        {
            var acc = System.Runtime.Intrinsics.Vector256<int>.Zero;
            for (var y = 0; y < 8; y++)
            {
                var row = System.Runtime.Intrinsics.Vector256.Create<int>(scratch.AsSpan(y * 8, 8));
                var factor = System.Runtime.Intrinsics.Vector256.Create(Matrix[y * 8 + v]);
                acc = System.Runtime.Intrinsics.Vector256.Add(acc, System.Runtime.Intrinsics.Vector256.Multiply(row, factor));
            }

            System.Runtime.Intrinsics.Vector256.StoreUnsafe(acc, ref System.Runtime.InteropServices.MemoryMarshal.GetReference(lanes));
            var outputRow = v * 8;
            for (var u = 0; u < 8; u++)
            {
                var value = lanes[u];
                var coefficient = (value + (1 << 19)) >> 20;
                var quant = quantZigZag[NaturalToZigZag[outputRow + u]];
                block[outputRow + u] = SkipQuantize ? coefficient : Quantize(coefficient, quant);
            }
        }
    }

    /// <summary>
    /// 候选：两趟都用 int32 + 矩阵转置（标准 CONST_BITS/PASS1_BITS 形态），
    /// 取代第二趟的 64 位 Widen 累加。一趟后右移 14 位控制量级，末移位 20 位。
    /// </summary>
    public static void TransformInt32Both(int[] block, int[] scratch, byte[] quantZigZag)
    {
        Span<int> lanes = stackalloc int[8];
        Span<int> tmp = stackalloc int[64];

        // 一趟：按行，8 通道并行
        for (var y = 0; y < 8; y++)
        {
            var rowBase = y * 8;
            var acc = System.Runtime.Intrinsics.Vector256<int>.Zero;
            for (var x = 0; x < 8; x++)
            {
                var value = System.Runtime.Intrinsics.Vector256.Create(block[rowBase + x]);
                var matrixRow = System.Runtime.Intrinsics.Vector256.Create<int>(Matrix.AsSpan(x * 8, 8));
                acc = System.Runtime.Intrinsics.Vector256.Add(acc, System.Runtime.Intrinsics.Vector256.Multiply(value, matrixRow));
            }

            System.Runtime.Intrinsics.Vector256.StoreUnsafe(acc, ref System.Runtime.InteropServices.MemoryMarshal.GetReference(lanes));
            for (var u = 0; u < 8; u++)
            {
                var v = lanes[u];
                scratch[rowBase + u] = (v + (1 << 13)) >> 14;
            }
        }

        // 转置：scratch[y][u] → tmp[u][y]
        for (var y = 0; y < 8; y++)
        {
            for (var u = 0; u < 8; u++) tmp[u * 8 + y] = scratch[y * 8 + u];
        }

        // 二趟：对转置后的每行做同样的 8 通道并行，结果再转置回来
        for (var v = 0; v < 8; v++)
        {
            var rowBase = v * 8;
            var acc = System.Runtime.Intrinsics.Vector256<int>.Zero;
            for (var y = 0; y < 8; y++)
            {
                var value = System.Runtime.Intrinsics.Vector256.Create(tmp[rowBase + y]);
                var matrixRow = System.Runtime.Intrinsics.Vector256.Create<int>(Matrix.AsSpan(y * 8, 8));
                acc = System.Runtime.Intrinsics.Vector256.Add(acc, System.Runtime.Intrinsics.Vector256.Multiply(value, matrixRow));
            }

            System.Runtime.Intrinsics.Vector256.StoreUnsafe(acc, ref System.Runtime.InteropServices.MemoryMarshal.GetReference(lanes));
            for (var u = 0; u < 8; u++)
            {
                // tmp 的 [v][u] 即真实结果 [u][v]，写回时按 v*8+u 转置
                var value = lanes[u];
                scratch[u * 8 + v] = (value + (1 << 19)) >> 20;
            }
        }

        for (var i = 0; i < 64; i++)
        {
            var quant = quantZigZag[NaturalToZigZag[i]];
            block[i] = Quantize(scratch[i], quant);
        }
    }

    private static long RoundShift(long sum) => sum >= 0 ? (sum + Round) >> Shift : -((-sum + Round) >> Shift);

    /// <summary>诊断：跳过量化（只做变换），用于分离两段耗时。</summary>
    internal static bool SkipQuantize;

    private static int Quantize(int coefficient, int quant)
    {
        if (quant == 0) return coefficient;
        return coefficient >= 0
            ? (coefficient + quant / 2) / quant
            : -((-coefficient + quant / 2) / quant);
    }
}
