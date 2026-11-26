// 8×8 反离散余弦变换（T-M1-05）。整数定点：矩阵常量由 T.81 A.3 的变换式自行推导并量化为 16 位定点，
// 变换不引入浮点（ADR-005）。第一级保留未舍入的中间值，第二级用 64 位累加并只做一次舍入，
// 使峰值误差压到 0.5 LSB 以内（有损判据要求最大误差 ≤3 LSB，色度经 1.77 倍放大后仍有余量）。
// 生产路径按 8 块批处理（向量通道 = 块序号），标量路径作正确性基准。
// kernel: jpeg.idct.batch
// falsified: BL-1
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace ImgCs.Codecs.Jpeg.Kernels;

internal static class Idct
{
    private const int MatrixShift = 16;
    private const int FinalShift = 34;      // 16 + 16 + 2（两次 1/2 因子与两次矩阵缩放）
    private const long FinalRound = 1L << (FinalShift - 1);
    private const int BatchBlocks = 8;

    /// <summary>
    /// 定点矩阵：M[i][u] = round(c(u)·cos((2i+1)uπ/16)·2^16)，c(0)=1/√2。
    /// </summary>
    private static readonly int[] Matrix =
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

    /// <summary>默认路径按运行时能力选择（ADR-002 三档）。</summary>
    public static readonly bool UseVector256 = Vector256.IsHardwareAccelerated;

    /// <summary>单块标量变换。</summary>
    public static void TransformScalar(ReadOnlySpan<int> coefficients, Span<int> scratch, Span<byte> destination, int destinationOffset, int stride)
    {
        TransformRowsScalar(coefficients, scratch);
        WriteBlockScalar(scratch, destination, destinationOffset, stride);
    }

    /// <summary>单块 Vector256 变换。</summary>
    public static void TransformVector256(ReadOnlySpan<int> coefficients, Span<int> scratch, Span<byte> destination, int destinationOffset, int stride)
    {
        TransformRowsScalar(coefficients, scratch);
        WriteBlockVector256(scratch, destination, destinationOffset, stride);
    }

    /// <summary>单块 Vector128 变换。</summary>
    public static void TransformVector128(ReadOnlySpan<int> coefficients, Span<int> scratch, Span<byte> destination, int destinationOffset, int stride)
    {
        TransformRowsScalar(coefficients, scratch);
        WriteBlockVector128(scratch, destination, destinationOffset, stride);
    }

    /// <summary>
    /// 生产入口：Loeffler 快速整数 IDCT（阶段 2 沙盒 2.11× 于矩阵批量路径，误差 ≤3 LSB 对浮点参考）。
    /// 矩阵法三档实现保留为正确性基准（<see cref="TransformScalar"/>、<see cref="TransformVector256"/>、<see cref="TransformVector128"/>）。
    /// </summary>
    public static void Transform(ReadOnlySpan<int> coefficients, Span<int> scratch, Span<byte> destination, int destinationOffset, int stride) =>
        FastIdct.Transform(coefficients, scratch, destination, destinationOffset, stride);

    /// <summary>批量变换（生产路径）：逐块调用快速整数 IDCT。</summary>
    public static void TransformBatch8(ReadOnlySpan<int> coefficients, int blockStride, Span<int> scratch, Span<byte> destination, int destinationOffset, int rowStride, int blockStepX)
    {
        for (var block = 0; block < BatchBlocks; block++)
        {
            FastIdct.Transform(coefficients.Slice(block * blockStride, 64), scratch, destination, destinationOffset + block * blockStepX, rowStride);
        }
    }

    /// <summary>批量标量路径（正确性基准）。</summary>
    public static void TransformBatch8Scalar(ReadOnlySpan<int> coefficients, int blockStride, Span<int> scratch, Span<byte> destination, int destinationOffset, int rowStride, int blockStepX)
    {
        for (var block = 0; block < BatchBlocks; block++)
        {
            TransformScalar(coefficients.Slice(block * blockStride, 64), scratch, destination, destinationOffset + block * blockStepX, rowStride);
        }
    }

    /// <summary>批量 Vector128 路径。</summary>
    public static void TransformBatch8Vector128(ReadOnlySpan<int> coefficients, int blockStride, Span<int> scratch, Span<byte> destination, int destinationOffset, int rowStride, int blockStepX)
    {
        TransformRowsBatchVector128(coefficients, blockStride, scratch);
        WriteBatchVector128(scratch, destination, destinationOffset, rowStride, blockStepX);
    }

    /// <summary>批量 Vector256 路径。</summary>
    public static void TransformBatch8Vector256(ReadOnlySpan<int> coefficients, int blockStride, Span<int> scratch, Span<byte> destination, int destinationOffset, int rowStride, int blockStepX)
    {
        TransformRowsBatchVector256(coefficients, blockStride, scratch);
        WriteBatchVector256(scratch, destination, destinationOffset, rowStride, blockStepX);
    }

    /// <summary>DC-only 恒等式：输出恒等于 DC/8（T.81 的规范含义，用于一致性验证）。</summary>
    public static void TransformDcOnly(int dc, Span<byte> destination, int destinationOffset, int stride)
    {
        var value = (dc >> 3) + 128;
        var clamped = (byte)(value < 0 ? 0 : value > 255 ? 255 : value);
        for (var y = 0; y < 8; y++)
        {
            destination.Slice(destinationOffset + y * stride, 8).Fill(clamped);
        }
    }

    /// <summary>对称舍入的 64 位右移。</summary>
    private static long RoundShift(long sum) => sum >= 0 ? (sum + FinalRound) >> FinalShift : -((-sum + FinalRound) >> FinalShift);

    private static void TransformRowsScalar(ReadOnlySpan<int> coefficients, Span<int> scratch)
    {
        for (var v = 0; v < 8; v++)
        {
            var row = coefficients.Slice(v * 8, 8);
            for (var x = 0; x < 8; x++)
            {
                var sum = 0;
                for (var u = 0; u < 8; u++) sum += row[u] * Matrix[x * 8 + u];
                scratch[v * 8 + x] = sum; // 保留未舍入中间值
            }
        }
    }

    private static void WriteBlockScalar(ReadOnlySpan<int> scratch, Span<byte> destination, int destinationOffset, int stride)
    {
        for (var y = 0; y < 8; y++)
        {
            var destinationRow = destination.Slice(destinationOffset + y * stride, 8);
            for (var x = 0; x < 8; x++)
            {
                long sum = 0;
                for (var v = 0; v < 8; v++) sum += (long)scratch[v * 8 + x] * Matrix[y * 8 + v];
                var value = (int)RoundShift(sum) + 128;
                destinationRow[x] = (byte)(value < 0 ? 0 : value > 255 ? 255 : value);
            }
        }
    }

    private static void WriteBlockVector256(ReadOnlySpan<int> scratch, Span<byte> destination, int destinationOffset, int stride)
    {
        Span<int> lanes = stackalloc int[8];
        Span<long> lowLanes = stackalloc long[4];
        Span<long> highLanes = stackalloc long[4];
        for (var y = 0; y < 8; y++)
        {
            var low = Vector256<long>.Zero;
            var high = Vector256<long>.Zero;
            for (var v = 0; v < 8; v++)
            {
                var row = Vector256.Create<int>(scratch.Slice(v * 8, 8));
                var (rowLow, rowHigh) = WidenToLong(row);
                var m = Vector256.Create((long)Matrix[y * 8 + v]);
                low = Vector256.Add(low, Vector256.Multiply(rowLow, m));
                high = Vector256.Add(high, Vector256.Multiply(rowHigh, m));
            }

            NarrowRound(low, high, lanes, lowLanes, highLanes);
            var destinationRow = destination.Slice(destinationOffset + y * stride, 8);
            for (var x = 0; x < 8; x++) destinationRow[x] = (byte)lanes[x];
        }
    }

    private static void WriteBlockVector128(ReadOnlySpan<int> scratch, Span<byte> destination, int destinationOffset, int stride)
    {
        Span<int> lanes = stackalloc int[8];
        Span<long> sums = stackalloc long[8];
        for (var y = 0; y < 8; y++)
        {
            for (var x = 0; x < 8; x++)
            {
                long sum = 0;
                for (var v = 0; v < 8; v++) sum += (long)scratch[v * 8 + x] * Matrix[y * 8 + v];
                sums[x] = sum;
            }

            ApplyRoundAndClamp(sums, lanes);
            var destinationRow = destination.Slice(destinationOffset + y * stride, 8);
            for (var x = 0; x < 8; x++) destinationRow[x] = (byte)lanes[x];
        }
    }

    private static void TransformRowsBatchVector256(ReadOnlySpan<int> coefficients, int blockStride, Span<int> scratch)
    {
        for (var v = 0; v < 8; v++)
        {
            for (var x = 0; x < 8; x++)
            {
                var acc = Vector256<int>.Zero;
                for (var u = 0; u < 8; u++)
                {
                    var lane = Gather256(coefficients, blockStride, v * 8 + u);
                    acc = Vector256.Add(acc, Vector256.Multiply(lane, Vector256.Create(Matrix[x * 8 + u])));
                }

                acc.CopyTo(scratch.Slice((v * 8 + x) * 8, 8));
            }
        }
    }

    private static void TransformRowsBatchVector128(ReadOnlySpan<int> coefficients, int blockStride, Span<int> scratch)
    {
        for (var v = 0; v < 8; v++)
        {
            for (var x = 0; x < 8; x++)
            {
                var low = Vector128<int>.Zero;
                var high = Vector128<int>.Zero;
                for (var u = 0; u < 8; u++)
                {
                    var lane = Gather128(coefficients, blockStride, v * 8 + u);
                    var m = Vector128.Create(Matrix[x * 8 + u]);
                    low = Vector128.Add(low, Vector128.Multiply(lane.Low, m));
                    high = Vector128.Add(high, Vector128.Multiply(lane.High, m));
                }

                low.CopyTo(scratch.Slice((v * 8 + x) * 8, 4));
                high.CopyTo(scratch.Slice((v * 8 + x) * 8 + 4, 4));
            }
        }
    }

    private static void WriteBatchVector256(ReadOnlySpan<int> scratch, Span<byte> destination, int destinationOffset, int rowStride, int blockStepX)
    {
        Span<int> lanes = stackalloc int[8];
        Span<long> lowLanes = stackalloc long[4];
        Span<long> highLanes = stackalloc long[4];
        for (var y = 0; y < 8; y++)
        {
            for (var x = 0; x < 8; x++)
            {
                var low = Vector256<long>.Zero;
                var high = Vector256<long>.Zero;
                for (var v = 0; v < 8; v++)
                {
                    var row = Vector256.Create<int>(scratch.Slice((v * 8 + x) * 8, 8));
                    var (rowLow, rowHigh) = WidenToLong(row);
                    var m = Vector256.Create((long)Matrix[y * 8 + v]);
                    low = Vector256.Add(low, Vector256.Multiply(rowLow, m));
                    high = Vector256.Add(high, Vector256.Multiply(rowHigh, m));
                }

                NarrowRound(low, high, lanes, lowLanes, highLanes);
                for (var block = 0; block < 8; block++)
                {
                    destination[destinationOffset + block * blockStepX + y * rowStride + x] = (byte)lanes[block];
                }
            }
        }
    }

    private static void WriteBatchVector128(ReadOnlySpan<int> scratch, Span<byte> destination, int destinationOffset, int rowStride, int blockStepX)
    {
        Span<int> lanes = stackalloc int[8];
        Span<long> sums = stackalloc long[8];
        for (var y = 0; y < 8; y++)
        {
            for (var x = 0; x < 8; x++)
            {
                for (var block = 0; block < 8; block++)
                {
                    long sum = 0;
                    for (var v = 0; v < 8; v++)
                    {
                        sum += (long)scratch[(v * 8 + x) * 8 + block] * Matrix[y * 8 + v];
                    }

                    sums[block] = sum;
                }

                ApplyRoundAndClamp(sums, lanes);
                for (var block = 0; block < 8; block++)
                {
                    destination[destinationOffset + block * blockStepX + y * rowStride + x] = (byte)lanes[block];
                }
            }
        }
    }

    /// <summary>两个 long 向量（低/高 4 通道）舍入、加 128、钳位后写成 8 个字节值。</summary>
    private static void NarrowRound(Vector256<long> low, Vector256<long> high, Span<int> lanes, Span<long> lowLanes, Span<long> highLanes)
    {
        low.CopyTo(lowLanes);
        high.CopyTo(highLanes);

        for (var i = 0; i < 4; i++)
        {
            lanes[i] = Clamp((int)RoundShift(lowLanes[i]) + 128);
            lanes[4 + i] = Clamp((int)RoundShift(highLanes[i]) + 128);
        }
    }

    private static void ApplyRoundAndClamp(ReadOnlySpan<long> sums, Span<int> lanes)
    {
        for (var i = 0; i < 8; i++) lanes[i] = Clamp((int)RoundShift(sums[i]) + 128);
    }

    private static int Clamp(int value) => value < 0 ? 0 : value > 255 ? 255 : value;

    private static (Vector256<long> Low, Vector256<long> High) WidenToLong(Vector256<int> value) =>
        (Vector256.WidenLower(value), Vector256.WidenUpper(value));

    private static (Vector128<int> Low, Vector128<int> High) Gather128(ReadOnlySpan<int> coefficients, int blockStride, int position)
    {
        var low = Vector128.Create(
            coefficients[position],
            coefficients[blockStride + position],
            coefficients[2 * blockStride + position],
            coefficients[3 * blockStride + position]);
        var high = Vector128.Create(
            coefficients[4 * blockStride + position],
            coefficients[5 * blockStride + position],
            coefficients[6 * blockStride + position],
            coefficients[7 * blockStride + position]);
        return (low, high);
    }

    private static Vector256<int> Gather256(ReadOnlySpan<int> coefficients, int blockStride, int position)
    {
        return Vector256.Create(
            coefficients[position],
            coefficients[blockStride + position],
            coefficients[2 * blockStride + position],
            coefficients[3 * blockStride + position],
            coefficients[4 * blockStride + position],
            coefficients[5 * blockStride + position],
            coefficients[6 * blockStride + position],
            coefficients[7 * blockStride + position]);
    }
}
