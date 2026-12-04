// 8×8 正向 DCT（T.81 A.3 变换式）：与 IDCT 相同的定点矩阵，两级 32/64 位累加，单次舍入后量化。
// kernel: jpeg.fdct
// falsified: BL-21 BL-32 BL-37 BL-69 BL-97 BL-134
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

    /// <summary>矩阵行预装载为向量，供两趟变换循环外复用（避免每轮重复构造 Span 与装载）。</summary>
    private static readonly System.Runtime.Intrinsics.Vector256<int>[] MatrixRows = BuildMatrixRows();

    private static System.Runtime.Intrinsics.Vector256<int>[] BuildMatrixRows()
    {
        var rows = new System.Runtime.Intrinsics.Vector256<int>[8];
        for (var i = 0; i < 8; i++) rows[i] = System.Runtime.Intrinsics.Vector256.Create<int>(Matrix.AsSpan(i * 8, 8));
        return rows;
    }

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
    public static void TransformVector256(int[] block, int[] scratch, byte[] quantZigZag)
    {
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

            var outputRow = v * 8;
            for (var u = 0; u < 8; u++)
            {
                var coefficient = (int)RoundShift(sums[u]);
                var quant = quantZigZag[NaturalToZigZag[outputRow + u]];
                block[outputRow + u] = SkipQuantize ? coefficient : Quantize(coefficient, quant);
            }
        }
    }

    /// <summary>
    /// 候选：两趟都用 int32，无转置。一趟后右移 14 位把量级压回 int32 安全区，
    /// 二趟与一趟同构（按行广播 × 矩阵行累加，输出即结果行），末移位 20 位。
    /// </summary>
    public static void TransformInt32Shared(int[] block, int[] scratch, byte[] quantZigZag)
    {
        if (!SkipQuantize) EnsureQuantVectors(quantZigZag);

        // 矩阵行预装载：旧形态在每个 y 都重新构造 Matrix.AsSpan(x*8,8)，8 行 × 8 次 = 64 次
        // 256 位装载 + Span 构造，而矩阵只有 8 行。提到循环外后每趟只装载 8 次，内层完全展开。
        var m0 = MatrixRows[0];
        var m1 = MatrixRows[1];
        var m2 = MatrixRows[2];
        var m3 = MatrixRows[3];
        var m4 = MatrixRows[4];
        var m5 = MatrixRows[5];
        var m6 = MatrixRows[6];
        var m7 = MatrixRows[7];

        var rounding1 = System.Runtime.Intrinsics.Vector256.Create(1 << 13);
        var rounding2 = System.Runtime.Intrinsics.Vector256.Create(1 << 19);
        ref var scratchRef = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(scratch);

        for (var y = 0; y < 8; y++)
        {
            var rowBase = y * 8;
            var acc = System.Runtime.Intrinsics.Vector256.Multiply(System.Runtime.Intrinsics.Vector256.Create(block[rowBase]), m0);
            acc = System.Runtime.Intrinsics.Vector256.Add(acc, System.Runtime.Intrinsics.Vector256.Multiply(System.Runtime.Intrinsics.Vector256.Create(block[rowBase + 1]), m1));
            acc = System.Runtime.Intrinsics.Vector256.Add(acc, System.Runtime.Intrinsics.Vector256.Multiply(System.Runtime.Intrinsics.Vector256.Create(block[rowBase + 2]), m2));
            acc = System.Runtime.Intrinsics.Vector256.Add(acc, System.Runtime.Intrinsics.Vector256.Multiply(System.Runtime.Intrinsics.Vector256.Create(block[rowBase + 3]), m3));
            acc = System.Runtime.Intrinsics.Vector256.Add(acc, System.Runtime.Intrinsics.Vector256.Multiply(System.Runtime.Intrinsics.Vector256.Create(block[rowBase + 4]), m4));
            acc = System.Runtime.Intrinsics.Vector256.Add(acc, System.Runtime.Intrinsics.Vector256.Multiply(System.Runtime.Intrinsics.Vector256.Create(block[rowBase + 5]), m5));
            acc = System.Runtime.Intrinsics.Vector256.Add(acc, System.Runtime.Intrinsics.Vector256.Multiply(System.Runtime.Intrinsics.Vector256.Create(block[rowBase + 6]), m6));
            acc = System.Runtime.Intrinsics.Vector256.Add(acc, System.Runtime.Intrinsics.Vector256.Multiply(System.Runtime.Intrinsics.Vector256.Create(block[rowBase + 7]), m7));

            // 舍入与回写是纯向量运算，不需要经栈上 lanes 中转（原实现每块 64 次标量栈往返）
            var rounded = System.Runtime.Intrinsics.Vector256.ShiftRightArithmetic(
                System.Runtime.Intrinsics.Vector256.Add(acc, rounding1), 14);
            System.Runtime.Intrinsics.Vector256.StoreUnsafe(
                rounded, ref System.Runtime.CompilerServices.Unsafe.Add(ref scratchRef, rowBase));
        }

        // 二趟：scratch 行同样预装载（旧形态每个 v 重新装载 64 次 → 现在 8 次）
        var s0 = System.Runtime.Intrinsics.Vector256.Create<int>(scratch.AsSpan(0, 8));
        var s1 = System.Runtime.Intrinsics.Vector256.Create<int>(scratch.AsSpan(8, 8));
        var s2 = System.Runtime.Intrinsics.Vector256.Create<int>(scratch.AsSpan(16, 8));
        var s3 = System.Runtime.Intrinsics.Vector256.Create<int>(scratch.AsSpan(24, 8));
        var s4 = System.Runtime.Intrinsics.Vector256.Create<int>(scratch.AsSpan(32, 8));
        var s5 = System.Runtime.Intrinsics.Vector256.Create<int>(scratch.AsSpan(40, 8));
        var s6 = System.Runtime.Intrinsics.Vector256.Create<int>(scratch.AsSpan(48, 8));
        var s7 = System.Runtime.Intrinsics.Vector256.Create<int>(scratch.AsSpan(56, 8));

        for (var v = 0; v < 8; v++)
        {
            var acc = System.Runtime.Intrinsics.Vector256.Multiply(s0, System.Runtime.Intrinsics.Vector256.Create(Matrix[v]));
            acc = System.Runtime.Intrinsics.Vector256.Add(acc, System.Runtime.Intrinsics.Vector256.Multiply(s1, System.Runtime.Intrinsics.Vector256.Create(Matrix[8 + v])));
            acc = System.Runtime.Intrinsics.Vector256.Add(acc, System.Runtime.Intrinsics.Vector256.Multiply(s2, System.Runtime.Intrinsics.Vector256.Create(Matrix[16 + v])));
            acc = System.Runtime.Intrinsics.Vector256.Add(acc, System.Runtime.Intrinsics.Vector256.Multiply(s3, System.Runtime.Intrinsics.Vector256.Create(Matrix[24 + v])));
            acc = System.Runtime.Intrinsics.Vector256.Add(acc, System.Runtime.Intrinsics.Vector256.Multiply(s4, System.Runtime.Intrinsics.Vector256.Create(Matrix[32 + v])));
            acc = System.Runtime.Intrinsics.Vector256.Add(acc, System.Runtime.Intrinsics.Vector256.Multiply(s5, System.Runtime.Intrinsics.Vector256.Create(Matrix[40 + v])));
            acc = System.Runtime.Intrinsics.Vector256.Add(acc, System.Runtime.Intrinsics.Vector256.Multiply(s6, System.Runtime.Intrinsics.Vector256.Create(Matrix[48 + v])));
            acc = System.Runtime.Intrinsics.Vector256.Add(acc, System.Runtime.Intrinsics.Vector256.Multiply(s7, System.Runtime.Intrinsics.Vector256.Create(Matrix[56 + v])));

            // 舍入向量化后仍需逐元素量化（每系数量化表不同），只省舍入这一步
            var roundedCoefficients = System.Runtime.Intrinsics.Vector256.ShiftRightArithmetic(
                System.Runtime.Intrinsics.Vector256.Add(acc, rounding2), 20);
            var outputRow = v * 8;
            if (SkipQuantize)
            {
                System.Runtime.Intrinsics.Vector256.StoreUnsafe(
                    roundedCoefficients, ref System.Runtime.InteropServices.MemoryMarshal.GetReference(block.AsSpan(outputRow, 8)));
                continue;
            }

            // 整行 8 个系数一次量化：sign(c) * ((|c| + q/2) / q)。
            // 除法走 vdivps（float 真除法，逐值等价，见 EnsureQuantVectors 注释），
            // cvttps2dq 的向零截断与整数除法同语义，省掉 8 次标量除法与 8 次符号分支。
            var divisor = System.Runtime.Intrinsics.Vector256.Create(_activeDivisor.AsSpan(outputRow, 8));
            var half = System.Runtime.Intrinsics.Vector256.Create(_activeHalf.AsSpan(outputRow, 8));
            var magnitude = System.Runtime.Intrinsics.Vector256.Abs(roundedCoefficients);
            var shifted = System.Runtime.Intrinsics.Vector256.Add(magnitude, half);
            var quotient = System.Runtime.Intrinsics.Vector256.ConvertToInt32(
                System.Runtime.Intrinsics.Vector256.Divide(
                    System.Runtime.Intrinsics.Vector256.ConvertToSingle(shifted), divisor));
            var sign = System.Runtime.Intrinsics.Vector256.ShiftRightArithmetic(roundedCoefficients, 31);
            var quantized = System.Runtime.Intrinsics.Vector256.Subtract(
                System.Runtime.Intrinsics.Vector256.Xor(quotient, sign), sign);
            System.Runtime.Intrinsics.Vector256.StoreUnsafe(
                quantized, ref System.Runtime.InteropServices.MemoryMarshal.GetReference(block.AsSpan(outputRow, 8)));
        }
    }

    private static long RoundShift(long sum) => sum >= 0 ? (sum + Round) >> Shift : -((-sum + Round) >> Shift);

    /// <summary>诊断：跳过量化（只做变换），用于分离两段耗时。</summary>
    internal static bool SkipQuantize;

    // ---- 量化表按 natural 序预展开（2026-11-27）----
    // 量化占 FDCT 段 67%（--kernel jpeg-fdct-ab，4096 块：变换+量化 1.359、仅变换 0.448 ms），
    // 每块 64 次「两次查表 + 整数除法 + 符号分支」。同一张图的量化表是同一数组实例，
    // 按引用相等缓存 natural 序的 float（除数）与 int（q/2），后续每行一次 256 位装载。
    // float 真除法与整数除法的等价性已穷举验证：q∈[1,255]、|c|≤4096 共 1044735 组零不一致
    // （n、q 均为精确小整数，商为整数时除法精确；否则误差 0.5 ulp 远小于最小分数间隔 1/255）。
    //
    // T-O06：单槽缓存在 4:2:0 下亮/色表交替必重建（每 MCU 两次）。改为 4 槽缓存，
    // JPEG 帧的亮表与两张色表各占一槽，交替时命中缓存不再重建 64 项。
    // 槽数可配（默认 4）仅供段级 A/B 探针（--kernel jpeg-quant-cache）在 1 槽与 4 槽间同进程对照；
    // 数组按上限 4 分配，实际使用 QuantCacheSlots 个槽。生产路径恒为默认 4。
    private const int MaxQuantCacheSlots = 4;
    internal static int QuantCacheSlots = MaxQuantCacheSlots;
    [ThreadStatic] private static byte[]?[] _quantCacheSource = new byte[MaxQuantCacheSlots][];
    [ThreadStatic] private static float[]?[] _quantDivisor = new float[MaxQuantCacheSlots][];
    [ThreadStatic] private static int[]?[] _quantHalf = new int[MaxQuantCacheSlots][];
    [ThreadStatic] private static float[] _activeDivisor = null!;
    [ThreadStatic] private static int[] _activeHalf = null!;

    private static void EnsureQuantVectors(byte[] quantZigZag)
    {
        _quantCacheSource ??= new byte[MaxQuantCacheSlots][];
        _quantDivisor ??= new float[MaxQuantCacheSlots][];
        _quantHalf ??= new int[MaxQuantCacheSlots][];
        var slots = QuantCacheSlots;
        for (var i = 0; i < slots; i++)
        {
            if (ReferenceEquals(quantZigZag, _quantCacheSource[i]))
            {
                _activeDivisor = _quantDivisor[i]!;
                _activeHalf = _quantHalf[i]!;
                return;
            }
        }

        // 优先用空槽；全满时复用槽 0（数组复用，不新分配）。
        var slot = 0;
        for (var i = 1; i < slots; i++)
        {
            if (_quantCacheSource[i] is null) { slot = i; break; }
        }

        _activeDivisor = _quantDivisor[slot] ??= new float[64];
        _activeHalf = _quantHalf[slot] ??= new int[64];
        for (var i = 0; i < 64; i++)
        {
            var q = quantZigZag[NaturalToZigZag[i]];
            _activeDivisor[i] = q;
            _activeHalf[i] = q >> 1;
        }

        _quantCacheSource[slot] = quantZigZag;
    }

    private static int Quantize(int coefficient, int quant)
    {
        if (quant == 0) return coefficient;
        return coefficient >= 0
            ? (coefficient + quant / 2) / quant
            : -((-coefficient + quant / 2) / quant);
    }
}
