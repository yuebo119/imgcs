// 8×8 反离散余弦变换（T-M1-05）。整数定点：矩阵常量由 T.81 A.3 的变换式自行推导并量化为 16 位定点，
// 变换不引入浮点（ADR-005）。生产路径按 8 块批处理，向量通道 = 块序号，标量路径作正确性基准。
using System.Runtime.Intrinsics;

namespace ImgCs.Codecs.Jpeg.Kernels;

internal static class Idct
{
    private const int Round = 1 << 16;
    private const int Shift = 17;
    private const int BatchBlocks = 8;

    /// <summary>
    /// 定点矩阵：M[i][u] = round(c(u)·cos((2i+1)uπ/16)·2^16)，c(0)=1/√2。
    /// 两级各含 1/2 因子，故移位为 16+1。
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

    /// <summary>
    /// 单块标量变换。系数为 64 个反量化值，输出 8×8 像素写入 destination（行间距 stride）。
    /// </summary>
    public static void TransformScalar(ReadOnlySpan<int> coefficients, Span<int> scratch, Span<byte> destination, int destinationOffset, int stride)
    {
        TransformRowsScalar(coefficients, scratch);
        WriteBlockScalar(scratch, destination, destinationOffset, stride);
    }

    /// <summary>单块 Vector256 变换。</summary>
    public static void TransformVector256(ReadOnlySpan<int> coefficients, Span<int> scratch, Span<byte> destination, int destinationOffset, int stride)
    {
        // 单块走批处理实现没有收益（只有一个有效通道），沿用行变换 + 向量列变换。
        TransformRowsScalar(coefficients, scratch);
        WriteBlockVector256(scratch, destination, destinationOffset, stride);
    }

    /// <summary>单块 Vector128 变换。</summary>
    public static void TransformVector128(ReadOnlySpan<int> coefficients, Span<int> scratch, Span<byte> destination, int destinationOffset, int stride)
    {
        TransformRowsScalar(coefficients, scratch);
        WriteBlockVector128(scratch, destination, destinationOffset, stride);
    }

    /// <summary>按运行能力选择单块路径。</summary>
    public static void Transform(ReadOnlySpan<int> coefficients, Span<int> scratch, Span<byte> destination, int destinationOffset, int stride)
    {
        if (UseVector256) TransformVector256(coefficients, scratch, destination, destinationOffset, stride);
        else TransformVector128(coefficients, scratch, destination, destinationOffset, stride);
    }

    /// <summary>
    /// 批量变换（生产路径）：8 个块同时变换，向量通道为块序号。
    /// <paramref name="coefficients"/> 中第 b 块起始于 b×blockStride（单位 int）；
    /// 第 b 块输出写到 destinationOffset + b×blockStepX 起、行间距 rowStride 的位置。
    /// 最后一批不足 8 块时由调用方补齐零块或改用单块路径。
    /// </summary>
    public static void TransformBatch8(ReadOnlySpan<int> coefficients, int blockStride, Span<int> scratch, Span<byte> destination, int destinationOffset, int rowStride, int blockStepX)
    {
        if (UseVector256)
        {
            TransformBatch8Vector256(coefficients, blockStride, scratch, destination, destinationOffset, rowStride, blockStepX);
        }
        else
        {
            TransformBatch8Vector128(coefficients, blockStride, scratch, destination, destinationOffset, rowStride, blockStepX);
        }
    }

    /// <summary>批量标量路径（正确性基准）。</summary>
    public static void TransformBatch8Scalar(ReadOnlySpan<int> coefficients, int blockStride, Span<int> scratch, Span<byte> destination, int destinationOffset, int rowStride, int blockStepX)
    {
        for (var block = 0; block < BatchBlocks; block++)
        {
            var source = coefficients.Slice(block * blockStride, 64);
            TransformScalar(source, scratch, destination, destinationOffset + block * blockStepX, rowStride);
        }
    }

    /// <summary>批量 Vector128 路径。</summary>
    public static void TransformBatch8Vector128(ReadOnlySpan<int> coefficients, int blockStride, Span<int> scratch, Span<byte> destination, int destinationOffset, int rowStride, int blockStepX)
    {
        TransformRowsBatchVector128(coefficients, blockStride, scratch);
        WriteBatchVector128(scratch, destination, destinationOffset, rowStride, blockStepX);
    }

    /// <summary>第一级（行变换）批量 Vector128：scratch 按 [系数位置][块] 存放。</summary>
    internal static void TransformRowsBatchVector128(ReadOnlySpan<int> coefficients, int blockStride, Span<int> scratch)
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

                var lowShifted = Vector128.ShiftRightArithmetic(Vector128.Add(low, Vector128.Create(Round)), Shift);
                var highShifted = Vector128.ShiftRightArithmetic(Vector128.Add(high, Vector128.Create(Round)), Shift);
                lowShifted.CopyTo(scratch.Slice((v * 8 + x) * 8, 4));
                highShifted.CopyTo(scratch.Slice((v * 8 + x) * 8 + 4, 4));
            }
        }
    }

    /// <summary>批量 Vector256 路径。</summary>
    public static void TransformBatch8Vector256(ReadOnlySpan<int> coefficients, int blockStride, Span<int> scratch, Span<byte> destination, int destinationOffset, int rowStride, int blockStepX)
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

                var shifted = Vector256.ShiftRightArithmetic(Vector256.Add(acc, Vector256.Create(Round)), Shift);
                shifted.CopyTo(scratch.Slice((v * 8 + x) * 8, 8));
            }
        }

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

    private static void TransformRowsScalar(ReadOnlySpan<int> coefficients, Span<int> scratch)
    {
        for (var v = 0; v < 8; v++)
        {
            var row = coefficients.Slice(v * 8, 8);
            for (var x = 0; x < 8; x++)
            {
                long sum = 0;
                for (var u = 0; u < 8; u++) sum += (long)row[u] * Matrix[x * 8 + u];
                scratch[v * 8 + x] = (int)((sum + Round) >> Shift);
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
                var value = (int)((sum + Round) >> Shift) + 128;
                destinationRow[x] = (byte)(value < 0 ? 0 : value > 255 ? 255 : value);
            }
        }
    }

    private static void WriteBlockVector256(ReadOnlySpan<int> scratch, Span<byte> destination, int destinationOffset, int stride)
    {
        for (var y = 0; y < 8; y++)
        {
            var acc = Vector256<int>.Zero;
            for (var v = 0; v < 8; v++)
            {
                var row = Vector256.Create<int>(scratch.Slice(v * 8, 8));
                acc = Vector256.Add(acc, Vector256.Multiply(row, Vector256.Create(Matrix[y * 8 + v])));
            }

            var shifted = Vector256.ShiftRightArithmetic(Vector256.Add(acc, Vector256.Create(Round)), Shift);
            var clamped = Vector256.Min(Vector256.Max(Vector256.Add(shifted, Vector256.Create(128)), Vector256<int>.Zero), Vector256.Create(255));
            var destinationRow = destination.Slice(destinationOffset + y * stride, 8);
            for (var x = 0; x < 8; x++) destinationRow[x] = (byte)clamped.GetElement(x);
        }
    }

    private static void WriteBlockVector128(ReadOnlySpan<int> scratch, Span<byte> destination, int destinationOffset, int stride)
    {
        for (var y = 0; y < 8; y++)
        {
            var low = Vector128<int>.Zero;
            var high = Vector128<int>.Zero;
            for (var v = 0; v < 8; v++)
            {
                var row = scratch.Slice(v * 8, 8);
                var scalar = Vector128.Create(Matrix[y * 8 + v]);
                low = Vector128.Add(low, Vector128.Multiply(Vector128.Create<int>(row[..4]), scalar));
                high = Vector128.Add(high, Vector128.Multiply(Vector128.Create<int>(row[4..]), scalar));
            }

            var lowClamped = Clamp128(low);
            var highClamped = Clamp128(high);
            var destinationRow = destination.Slice(destinationOffset + y * stride, 8);
            for (var x = 0; x < 4; x++)
            {
                destinationRow[x] = (byte)lowClamped.GetElement(x);
                destinationRow[4 + x] = (byte)highClamped.GetElement(x);
            }
        }
    }

    private static void WriteBatchVector256(ReadOnlySpan<int> scratch, Span<byte> destination, int destinationOffset, int rowStride, int blockStepX)
    {
        Span<byte> lanes = stackalloc byte[8];
        for (var y = 0; y < 8; y++)
        {
            for (var x = 0; x < 8; x++)
            {
                var acc = Vector256<int>.Zero;
                for (var v = 0; v < 8; v++)
                {
                    var h = Vector256.Create<int>(scratch.Slice((v * 8 + x) * 8, 8));
                    acc = Vector256.Add(acc, Vector256.Multiply(h, Vector256.Create(Matrix[y * 8 + v])));
                }

                var shifted = Vector256.ShiftRightArithmetic(Vector256.Add(acc, Vector256.Create(Round)), Shift);
                var clamped = Vector256.Min(Vector256.Max(Vector256.Add(shifted, Vector256.Create(128)), Vector256<int>.Zero), Vector256.Create(255));
                for (var block = 0; block < 8; block++) lanes[block] = (byte)clamped.GetElement(block);

                for (var block = 0; block < 8; block++)
                {
                    destination[destinationOffset + block * blockStepX + y * rowStride + x] = lanes[block];
                }
            }
        }
    }

    private static void WriteBatchVector128(ReadOnlySpan<int> scratch, Span<byte> destination, int destinationOffset, int rowStride, int blockStepX)
    {
        Span<byte> lanes = stackalloc byte[8];
        for (var y = 0; y < 8; y++)
        {
            for (var x = 0; x < 8; x++)
            {
                var low = Vector128<int>.Zero;
                var high = Vector128<int>.Zero;
                for (var v = 0; v < 8; v++)
                {
                    var h = scratch.Slice((v * 8 + x) * 8, 8);
                    var scalar = Vector128.Create(Matrix[y * 8 + v]);
                    low = Vector128.Add(low, Vector128.Multiply(Vector128.Create<int>(h[..4]), scalar));
                    high = Vector128.Add(high, Vector128.Multiply(Vector128.Create<int>(h[4..]), scalar));
                }

                var lowClamped = Clamp128(low);
                var highClamped = Clamp128(high);
                for (var block = 0; block < 4; block++)
                {
                    lanes[block] = (byte)lowClamped.GetElement(block);
                    lanes[4 + block] = (byte)highClamped.GetElement(block);
                }

                for (var block = 0; block < 8; block++)
                {
                    destination[destinationOffset + block * blockStepX + y * rowStride + x] = lanes[block];
                }
            }
        }
    }

    private static Vector128<int> Clamp128(Vector128<int> value)
    {
        var shifted = Vector128.ShiftRightArithmetic(Vector128.Add(value, Vector128.Create(Round)), Shift);
        return Vector128.Min(Vector128.Max(Vector128.Add(shifted, Vector128.Create(128)), Vector128<int>.Zero), Vector128.Create(255));
    }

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
