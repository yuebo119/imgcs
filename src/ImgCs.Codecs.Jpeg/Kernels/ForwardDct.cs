// 8×8 正向 DCT（T.81 A.3 变换式）：与 IDCT 相同的定点矩阵，两级 32/64 位累加，单次舍入后量化。
// kernel: jpeg.fdct
// falsified: BL-21 BL-32 BL-37 BL-69 BL-97 BL-134
using System.Runtime.Intrinsics;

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
            var divisor = System.Runtime.Intrinsics.Vector256.Create(_quantDivisor!.AsSpan(outputRow, 8));
            var half = System.Runtime.Intrinsics.Vector256.Create(_quantHalf!.AsSpan(outputRow, 8));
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
    [ThreadStatic] private static byte[]? _quantCacheSource;
    [ThreadStatic] private static float[]? _quantDivisor;
    [ThreadStatic] private static int[]? _quantHalf;

    private static void EnsureQuantVectors(byte[] quantZigZag)
    {
        if (ReferenceEquals(quantZigZag, _quantCacheSource)) return;

        var divisor = _quantDivisor ??= new float[64];
        var half = _quantHalf ??= new int[64];
        for (var i = 0; i < 64; i++)
        {
            var q = quantZigZag[NaturalToZigZag[i]];
            divisor[i] = q;
            half[i] = q >> 1;
        }

        _quantCacheSource = quantZigZag;
    }

    private static int Quantize(int coefficient, int quant)
    {
        if (quant == 0) return coefficient;
        return coefficient >= 0
            ? (coefficient + quant / 2) / quant
            : -((-coefficient + quant / 2) / quant);
    }

    // ---- 候选：Loeffler 8 点正向蝶形，8 列并行（2026-11-30）----
    // 矩阵法两趟各 64 次 pmulld；蝶形两趟各约 11 次向量乘法，与 IDCT 的 8 列并行同构。
    // 数值路径不同（定点常数与两级 descale），量化后系数可能有 ±1 差异，须产物/PSNR/体积实测。
    private const int BfConstBits = 13;
    private const int BfPass1Bits = 2;
    private const int BfFix0298631336 = 2446;
    private const int BfFix0390180644 = 3196;
    private const int BfFix0541196100 = 4433;
    private const int BfFix0765366865 = 6270;
    private const int BfFix0899976223 = 7373;
    private const int BfFix1175875602 = 9633;
    private const int BfFix1501321110 = 12299;
    private const int BfFix1847759065 = 15137;
    private const int BfFix1961570560 = 16069;
    private const int BfFix2053119869 = 16819;
    private const int BfFix2562915447 = 20995;
    private const int BfFix3072711026 = 25172;

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static System.Runtime.Intrinsics.Vector256<int> Desc(
        System.Runtime.Intrinsics.Vector256<int> value, int shift)
    {
        if (shift == 0) return value;
        return System.Runtime.Intrinsics.Vector256.ShiftRightArithmetic(
            System.Runtime.Intrinsics.Vector256.Add(value, System.Runtime.Intrinsics.Vector256.Create(1 << (shift - 1))),
            shift);
    }

    /// <summary>Loeffler 8 点正向 DCT 蝶形（libjpeg islow 形态），8 列各占一个 lane。</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static void Butterfly(
        ref System.Runtime.Intrinsics.Vector256<int> v0, ref System.Runtime.Intrinsics.Vector256<int> v1,
        ref System.Runtime.Intrinsics.Vector256<int> v2, ref System.Runtime.Intrinsics.Vector256<int> v3,
        ref System.Runtime.Intrinsics.Vector256<int> v4, ref System.Runtime.Intrinsics.Vector256<int> v5,
        ref System.Runtime.Intrinsics.Vector256<int> v6, ref System.Runtime.Intrinsics.Vector256<int> v7,
        int descaleShift, bool firstPass)
    {
        var tmp0 = System.Runtime.Intrinsics.Vector256.Add(v0, v7);
        var tmp7 = System.Runtime.Intrinsics.Vector256.Subtract(v0, v7);
        var tmp1 = System.Runtime.Intrinsics.Vector256.Add(v1, v6);
        var tmp6 = System.Runtime.Intrinsics.Vector256.Subtract(v1, v6);
        var tmp2 = System.Runtime.Intrinsics.Vector256.Add(v2, v5);
        var tmp5 = System.Runtime.Intrinsics.Vector256.Subtract(v2, v5);
        var tmp3 = System.Runtime.Intrinsics.Vector256.Add(v3, v4);
        var tmp4 = System.Runtime.Intrinsics.Vector256.Subtract(v3, v4);

        var tmp10 = System.Runtime.Intrinsics.Vector256.Add(tmp0, tmp3);
        var tmp13 = System.Runtime.Intrinsics.Vector256.Subtract(tmp0, tmp3);
        var tmp11 = System.Runtime.Intrinsics.Vector256.Add(tmp1, tmp2);
        var tmp12 = System.Runtime.Intrinsics.Vector256.Subtract(tmp1, tmp2);

        var even0 = firstPass
            ? System.Runtime.Intrinsics.Vector256.ShiftLeft(System.Runtime.Intrinsics.Vector256.Add(tmp10, tmp11), BfPass1Bits)
            : System.Runtime.Intrinsics.Vector256.Add(tmp10, tmp11);
        var even4 = firstPass
            ? System.Runtime.Intrinsics.Vector256.ShiftLeft(System.Runtime.Intrinsics.Vector256.Subtract(tmp10, tmp11), BfPass1Bits)
            : System.Runtime.Intrinsics.Vector256.Subtract(tmp10, tmp11);
        var z1 = System.Runtime.Intrinsics.Vector256.Multiply(
            System.Runtime.Intrinsics.Vector256.Add(tmp12, tmp13),
            System.Runtime.Intrinsics.Vector256.Create(BfFix0541196100));
        var even2 = Desc(System.Runtime.Intrinsics.Vector256.Add(
            System.Runtime.Intrinsics.Vector256.Multiply(tmp13, System.Runtime.Intrinsics.Vector256.Create(BfFix0765366865)), z1), descaleShift);
        var even6 = Desc(System.Runtime.Intrinsics.Vector256.Add(
            System.Runtime.Intrinsics.Vector256.Multiply(tmp12, System.Runtime.Intrinsics.Vector256.Create(-BfFix1847759065)), z1), descaleShift);

        var zz1 = System.Runtime.Intrinsics.Vector256.Add(tmp4, tmp7);
        var zz2 = System.Runtime.Intrinsics.Vector256.Add(tmp5, tmp6);
        var zz3 = System.Runtime.Intrinsics.Vector256.Add(tmp4, tmp6);
        var zz4 = System.Runtime.Intrinsics.Vector256.Add(tmp5, tmp7);
        var z5 = System.Runtime.Intrinsics.Vector256.Multiply(
            System.Runtime.Intrinsics.Vector256.Add(zz3, zz4),
            System.Runtime.Intrinsics.Vector256.Create(BfFix1175875602));

        var t4 = System.Runtime.Intrinsics.Vector256.Multiply(tmp4, System.Runtime.Intrinsics.Vector256.Create(BfFix0298631336));
        var t5 = System.Runtime.Intrinsics.Vector256.Multiply(tmp5, System.Runtime.Intrinsics.Vector256.Create(BfFix2053119869));
        var t6 = System.Runtime.Intrinsics.Vector256.Multiply(tmp6, System.Runtime.Intrinsics.Vector256.Create(BfFix3072711026));
        var t7 = System.Runtime.Intrinsics.Vector256.Multiply(tmp7, System.Runtime.Intrinsics.Vector256.Create(BfFix1501321110));
        var zz1b = System.Runtime.Intrinsics.Vector256.Multiply(zz1, System.Runtime.Intrinsics.Vector256.Create(-BfFix0899976223));
        var zz2b = System.Runtime.Intrinsics.Vector256.Multiply(zz2, System.Runtime.Intrinsics.Vector256.Create(-BfFix2562915447));
        var zz3b = System.Runtime.Intrinsics.Vector256.Add(
            System.Runtime.Intrinsics.Vector256.Multiply(zz3, System.Runtime.Intrinsics.Vector256.Create(-BfFix1961570560)), z5);
        var zz4b = System.Runtime.Intrinsics.Vector256.Add(
            System.Runtime.Intrinsics.Vector256.Multiply(zz4, System.Runtime.Intrinsics.Vector256.Create(-BfFix0390180644)), z5);

        v0 = even0;
        v1 = Desc(System.Runtime.Intrinsics.Vector256.Add(System.Runtime.Intrinsics.Vector256.Add(t7, zz1b), zz4b), descaleShift);
        v2 = even2;
        v3 = Desc(System.Runtime.Intrinsics.Vector256.Add(System.Runtime.Intrinsics.Vector256.Add(t6, zz2b), zz3b), descaleShift);
        v4 = even4;
        v5 = Desc(System.Runtime.Intrinsics.Vector256.Add(System.Runtime.Intrinsics.Vector256.Add(t5, zz2b), zz4b), descaleShift);
        v6 = even6;
        v7 = Desc(System.Runtime.Intrinsics.Vector256.Add(System.Runtime.Intrinsics.Vector256.Add(t4, zz1b), zz3b), descaleShift);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static void Transpose8x8(
        ref System.Runtime.Intrinsics.Vector256<int> m0, ref System.Runtime.Intrinsics.Vector256<int> m1,
        ref System.Runtime.Intrinsics.Vector256<int> m2, ref System.Runtime.Intrinsics.Vector256<int> m3,
        ref System.Runtime.Intrinsics.Vector256<int> m4, ref System.Runtime.Intrinsics.Vector256<int> m5,
        ref System.Runtime.Intrinsics.Vector256<int> m6, ref System.Runtime.Intrinsics.Vector256<int> m7)
    {
        var t0 = System.Runtime.Intrinsics.X86.Avx2.UnpackLow(m0, m1);
        var t1 = System.Runtime.Intrinsics.X86.Avx2.UnpackHigh(m0, m1);
        var t2 = System.Runtime.Intrinsics.X86.Avx2.UnpackLow(m2, m3);
        var t3 = System.Runtime.Intrinsics.X86.Avx2.UnpackHigh(m2, m3);
        var t4 = System.Runtime.Intrinsics.X86.Avx2.UnpackLow(m4, m5);
        var t5 = System.Runtime.Intrinsics.X86.Avx2.UnpackHigh(m4, m5);
        var t6 = System.Runtime.Intrinsics.X86.Avx2.UnpackLow(m6, m7);
        var t7 = System.Runtime.Intrinsics.X86.Avx2.UnpackHigh(m6, m7);

        var u0 = System.Runtime.Intrinsics.X86.Avx.UnpackLow(t0.AsDouble(), t2.AsDouble()).AsInt32();
        var u1 = System.Runtime.Intrinsics.X86.Avx.UnpackHigh(t0.AsDouble(), t2.AsDouble()).AsInt32();
        var u2 = System.Runtime.Intrinsics.X86.Avx.UnpackLow(t1.AsDouble(), t3.AsDouble()).AsInt32();
        var u3 = System.Runtime.Intrinsics.X86.Avx.UnpackHigh(t1.AsDouble(), t3.AsDouble()).AsInt32();
        var u4 = System.Runtime.Intrinsics.X86.Avx.UnpackLow(t4.AsDouble(), t6.AsDouble()).AsInt32();
        var u5 = System.Runtime.Intrinsics.X86.Avx.UnpackHigh(t4.AsDouble(), t6.AsDouble()).AsInt32();
        var u6 = System.Runtime.Intrinsics.X86.Avx.UnpackLow(t5.AsDouble(), t7.AsDouble()).AsInt32();
        var u7 = System.Runtime.Intrinsics.X86.Avx.UnpackHigh(t5.AsDouble(), t7.AsDouble()).AsInt32();

        m0 = System.Runtime.Intrinsics.Vector256.Create(u0.GetLower(), u4.GetLower());
        m1 = System.Runtime.Intrinsics.Vector256.Create(u1.GetLower(), u5.GetLower());
        m2 = System.Runtime.Intrinsics.Vector256.Create(u2.GetLower(), u6.GetLower());
        m3 = System.Runtime.Intrinsics.Vector256.Create(u3.GetLower(), u7.GetLower());
        m4 = System.Runtime.Intrinsics.Vector256.Create(u0.GetUpper(), u4.GetUpper());
        m5 = System.Runtime.Intrinsics.Vector256.Create(u1.GetUpper(), u5.GetUpper());
        m6 = System.Runtime.Intrinsics.Vector256.Create(u2.GetUpper(), u6.GetUpper());
        m7 = System.Runtime.Intrinsics.Vector256.Create(u3.GetUpper(), u7.GetUpper());
    }

    /// <summary>整行写出并量化（与矩阵法尾部同口径）。</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static void StoreQuantizedRow(int[] block, int outputRow, System.Runtime.Intrinsics.Vector256<int> rounded)
    {
        if (SkipQuantize)
        {
            System.Runtime.Intrinsics.Vector256.StoreUnsafe(
                rounded, ref System.Runtime.InteropServices.MemoryMarshal.GetReference(block.AsSpan(outputRow, 8)));
            return;
        }

        var divisor = System.Runtime.Intrinsics.Vector256.Create(_quantDivisor!.AsSpan(outputRow, 8));
        var half = System.Runtime.Intrinsics.Vector256.Create(_quantHalf!.AsSpan(outputRow, 8));
        var magnitude = System.Runtime.Intrinsics.Vector256.Abs(rounded);
        var shifted = System.Runtime.Intrinsics.Vector256.Add(magnitude, half);
        var quotient = System.Runtime.Intrinsics.Vector256.ConvertToInt32(
            System.Runtime.Intrinsics.Vector256.Divide(
                System.Runtime.Intrinsics.Vector256.ConvertToSingle(shifted), divisor));
        var sign = System.Runtime.Intrinsics.Vector256.ShiftRightArithmetic(rounded, 31);
        var quantized = System.Runtime.Intrinsics.Vector256.Subtract(
            System.Runtime.Intrinsics.Vector256.Xor(quotient, sign), sign);
        System.Runtime.Intrinsics.Vector256.StoreUnsafe(
            quantized, ref System.Runtime.InteropServices.MemoryMarshal.GetReference(block.AsSpan(outputRow, 8)));
    }

    /// <summary>
    /// 候选：Loeffler 蝶形 8 列并行（与 IdctVector 同构，正向版本）。输出与矩阵法可能有 ±1 系数差。
    /// </summary>
    public static void TransformButterfly(int[] block, int[] scratch, byte[] quantZigZag)
    {
        if (!SkipQuantize) EnsureQuantVectors(quantZigZag);

        var f0 = System.Runtime.Intrinsics.Vector256.Create<int>(block.AsSpan(0, 8));
        var f1 = System.Runtime.Intrinsics.Vector256.Create<int>(block.AsSpan(8, 8));
        var f2 = System.Runtime.Intrinsics.Vector256.Create<int>(block.AsSpan(16, 8));
        var f3 = System.Runtime.Intrinsics.Vector256.Create<int>(block.AsSpan(24, 8));
        var f4 = System.Runtime.Intrinsics.Vector256.Create<int>(block.AsSpan(32, 8));
        var f5 = System.Runtime.Intrinsics.Vector256.Create<int>(block.AsSpan(40, 8));
        var f6 = System.Runtime.Intrinsics.Vector256.Create<int>(block.AsSpan(48, 8));
        var f7 = System.Runtime.Intrinsics.Vector256.Create<int>(block.AsSpan(56, 8));

        Butterfly(ref f0, ref f1, ref f2, ref f3, ref f4, ref f5, ref f6, ref f7,
            BfConstBits - BfPass1Bits, firstPass: true);
        Transpose8x8(ref f0, ref f1, ref f2, ref f3, ref f4, ref f5, ref f6, ref f7);
        Butterfly(ref f0, ref f1, ref f2, ref f3, ref f4, ref f5, ref f6, ref f7,
            BfConstBits + BfPass1Bits, firstPass: false);
        Transpose8x8(ref f0, ref f1, ref f2, ref f3, ref f4, ref f5, ref f6, ref f7);

        var rounding = System.Runtime.Intrinsics.Vector256.Create(1 << (BfPass1Bits + 2));
        var shift = BfPass1Bits + 3;
        StoreQuantizedRow(block, 0, System.Runtime.Intrinsics.Vector256.ShiftRightArithmetic(
            System.Runtime.Intrinsics.Vector256.Add(f0, rounding), shift));
        StoreQuantizedRow(block, 8, System.Runtime.Intrinsics.Vector256.ShiftRightArithmetic(
            System.Runtime.Intrinsics.Vector256.Add(f1, rounding), shift));
        StoreQuantizedRow(block, 16, System.Runtime.Intrinsics.Vector256.ShiftRightArithmetic(
            System.Runtime.Intrinsics.Vector256.Add(f2, rounding), shift));
        StoreQuantizedRow(block, 24, System.Runtime.Intrinsics.Vector256.ShiftRightArithmetic(
            System.Runtime.Intrinsics.Vector256.Add(f3, rounding), shift));
        StoreQuantizedRow(block, 32, System.Runtime.Intrinsics.Vector256.ShiftRightArithmetic(
            System.Runtime.Intrinsics.Vector256.Add(f4, rounding), shift));
        StoreQuantizedRow(block, 40, System.Runtime.Intrinsics.Vector256.ShiftRightArithmetic(
            System.Runtime.Intrinsics.Vector256.Add(f5, rounding), shift));
        StoreQuantizedRow(block, 48, System.Runtime.Intrinsics.Vector256.ShiftRightArithmetic(
            System.Runtime.Intrinsics.Vector256.Add(f6, rounding), shift));
        StoreQuantizedRow(block, 56, System.Runtime.Intrinsics.Vector256.ShiftRightArithmetic(
            System.Runtime.Intrinsics.Vector256.Add(f7, rounding), shift));
    }
}
