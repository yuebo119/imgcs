// PNG 编码端行滤波（ISO/IEC 15948 第 9 章）。
// 编码端的预测器输入全部取自未滤波的原始行，五种滤波器之间、行内字节之间都没有依赖链；
// 解码端的 Sub/Average/Paeth 才因重建值串行而不可并行。因此这里每种滤波器都能整段向量化。
// kernel: png.row-filter
// falsified: none
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using V256 = System.Runtime.Intrinsics.Vector256;

namespace ImgCs.Codecs.Png.Kernels;

internal static class RowFilter
{
    /// <summary>
    /// 按滤波类型生成残差行，返回启发式代价（残差按有符号字节取绝对值求和）。
    /// 代价定义与标量版本逐位等价，选出的滤波器因此与既有标量路径一致。
    /// </summary>
    public static long Apply(int filter, int bytesPerPixel, ReadOnlySpan<byte> current, ReadOnlySpan<byte> previous, Span<byte> output) => filter switch
    {
        0 => None(current, output),
        1 => Sub(bytesPerPixel, current, output),
        2 => Up(current, previous, output),
        3 => Average(bytesPerPixel, current, previous, output),
        _ => Paeth(bytesPerPixel, current, previous, output),
    };

    /// <summary>滤波器 0（None）：残差即原始行。</summary>
    public static long None(ReadOnlySpan<byte> current, Span<byte> output)
    {
        current.CopyTo(output);
        return SumAbs(current);
    }

    /// <summary>滤波器 1（Sub）：残差 = 当前字节 − 左邻（同一行偏移 bytesPerPixel）。</summary>
    public static long Sub(int bytesPerPixel, ReadOnlySpan<byte> current, Span<byte> output)
    {
        var length = current.Length;
        var head = Math.Min(bytesPerPixel, length);
        long score = 0;
        for (var i = 0; i < head; i++)
        {
            output[i] = current[i];
            score += current[i] < 128 ? current[i] : 256 - current[i];
        }

        if (!V256.IsHardwareAccelerated || length - head < 32)
        {
            for (var i = head; i < length; i++) output[i] = (byte)(current[i] - current[i - bytesPerPixel]);
            return score + SumAbs(output[head..length]);
        }

        ref var srcRef = ref MemoryMarshal.GetReference(current);
        ref var dstRef = ref MemoryMarshal.GetReference(output);
        var accLo = Vector256<uint>.Zero;
        var accHi = Vector256<uint>.Zero;
        var index = head;
        for (; index + 32 <= length; index += 32)
        {
            var value = V256.LoadUnsafe(ref srcRef, (nuint)index);
            var left = V256.LoadUnsafe(ref srcRef, (nuint)(index - bytesPerPixel));
            var residual = V256.Subtract(value, left);
            V256.StoreUnsafe(residual, ref dstRef, (nuint)index);
            Accumulate(ref accLo, ref accHi, ByteAbs(residual));
        }

        score += Horizontal(accLo, accHi);
        for (; index < length; index++)
        {
            var residual = (byte)(current[index] - current[index - bytesPerPixel]);
            output[index] = residual;
            score += residual < 128 ? residual : 256 - residual;
        }

        return score;
    }

    /// <summary>滤波器 2（Up）：残差 = 当前字节 − 正上方字节，逐字节独立。</summary>
    public static long Up(ReadOnlySpan<byte> current, ReadOnlySpan<byte> previous, Span<byte> output)
    {
        var length = current.Length;
        if (!V256.IsHardwareAccelerated || length < 32)
        {
            for (var i = 0; i < length; i++) output[i] = (byte)(current[i] - previous[i]);
            return SumAbs(output[..length]);
        }

        ref var curRef = ref MemoryMarshal.GetReference(current);
        ref var prevRef = ref MemoryMarshal.GetReference(previous);
        ref var dstRef = ref MemoryMarshal.GetReference(output);
        var accLo = Vector256<uint>.Zero;
        var accHi = Vector256<uint>.Zero;
        var index = 0;
        for (; index + 32 <= length; index += 32)
        {
            var residual = V256.Subtract(
                V256.LoadUnsafe(ref curRef, (nuint)index),
                V256.LoadUnsafe(ref prevRef, (nuint)index));
            V256.StoreUnsafe(residual, ref dstRef, (nuint)index);
            Accumulate(ref accLo, ref accHi, ByteAbs(residual));
        }

        var score = Horizontal(accLo, accHi);
        for (; index < length; index++)
        {
            var residual = (byte)(current[index] - previous[index]);
            output[index] = residual;
            score += residual < 128 ? residual : 256 - residual;
        }

        return score;
    }

    /// <summary>滤波器 3（Average）：残差 = 当前字节 − ⌊(左邻 + 上方)/2⌋。</summary>
    public static long Average(int bytesPerPixel, ReadOnlySpan<byte> current, ReadOnlySpan<byte> previous, Span<byte> output)
    {
        var length = current.Length;
        var head = Math.Min(bytesPerPixel, length);
        long score = 0;
        for (var i = 0; i < head; i++)
        {
            var residual = (byte)(current[i] - (previous[i] >> 1));
            output[i] = residual;
            score += residual < 128 ? residual : 256 - residual;
        }

        if (!V256.IsHardwareAccelerated || length - head < 32)
        {
            for (var i = head; i < length; i++)
            {
                output[i] = (byte)(current[i] - ((current[i - bytesPerPixel] + previous[i]) >> 1));
            }

            return score + SumAbs(output[head..length]);
        }

        ref var curRef = ref MemoryMarshal.GetReference(current);
        ref var prevRef = ref MemoryMarshal.GetReference(previous);
        ref var dstRef = ref MemoryMarshal.GetReference(output);
        var accLo = Vector256<uint>.Zero;
        var accHi = Vector256<uint>.Zero;
        var index = head;
        for (; index + 32 <= length; index += 32)
        {
            var left = V256.LoadUnsafe(ref curRef, (nuint)(index - bytesPerPixel));
            var above = V256.LoadUnsafe(ref prevRef, (nuint)index);
            // 无溢出向下取整平均：(a & b) + ⌊(a ^ b)/2⌋ 与 ⌊(a+b)/2⌋ 等价
            var mean = V256.Add(V256.BitwiseAnd(left, above), V256.ShiftRightLogical(V256.Xor(left, above), 1));
            var residual = V256.Subtract(V256.LoadUnsafe(ref curRef, (nuint)index), mean);
            V256.StoreUnsafe(residual, ref dstRef, (nuint)index);
            Accumulate(ref accLo, ref accHi, ByteAbs(residual));
        }

        score += Horizontal(accLo, accHi);
        for (; index < length; index++)
        {
            var residual = (byte)(current[index] - ((current[index - bytesPerPixel] + previous[index]) >> 1));
            output[index] = residual;
            score += residual < 128 ? residual : 256 - residual;
        }

        return score;
    }

    /// <summary>滤波器 4（Paeth）：预测值取 a、b、c 三邻中与 a+b−c 最接近者。</summary>
    public static long Paeth(int bytesPerPixel, ReadOnlySpan<byte> current, ReadOnlySpan<byte> previous, Span<byte> output)
    {
        var length = current.Length;
        var head = Math.Min(bytesPerPixel, length);
        // 首像素无左邻：a = c = 0，Paeth 退化为 b（上邻）
        long score = 0;
        for (var i = 0; i < head; i++)
        {
            var residual = (byte)(current[i] - previous[i]);
            output[i] = residual;
            score += residual < 128 ? residual : 256 - residual;
        }

        if (!V256.IsHardwareAccelerated || length - head < 32)
        {
            for (var i = head; i < length; i++)
            {
                var a = current[i - bytesPerPixel];
                var b = previous[i];
                var c = previous[i - bytesPerPixel];
                output[i] = (byte)(current[i] - PaethPredict(a, b, c));
            }

            return score + SumAbs(output[head..length]);
        }

        ref var curRef = ref MemoryMarshal.GetReference(current);
        ref var prevRef = ref MemoryMarshal.GetReference(previous);
        ref var dstRef = ref MemoryMarshal.GetReference(output);
        var accLo = Vector256<uint>.Zero;
        var accHi = Vector256<uint>.Zero;
        var index = head;
        // 每轮 32 字节 = 两个 16 lane 的 short 向量
        for (; index + 32 <= length; index += 32)
        {
            var low = PaethHalf(ref curRef, ref prevRef, index, bytesPerPixel);
            var high = PaethHalf(ref curRef, ref prevRef, index + 16, bytesPerPixel);
            // 取低 8 位后落在 0..255，Narrow 的饱和分支不会触发（与 mod 256 残差等价）
            var residual = V256.Narrow(
                V256.BitwiseAnd(low, V256.Create((short)0xFF)).AsUInt16(),
                V256.BitwiseAnd(high, V256.Create((short)0xFF)).AsUInt16());
            V256.StoreUnsafe(residual, ref dstRef, (nuint)index);
            Accumulate(ref accLo, ref accHi, ByteAbs(residual));
        }

        score += Horizontal(accLo, accHi);
        for (; index < length; index++)
        {
            var a = current[index - bytesPerPixel];
            var b = previous[index];
            var c = previous[index - bytesPerPixel];
            var residual = (byte)(current[index] - PaethPredict(a, b, c));
            output[index] = residual;
            score += residual < 128 ? residual : 256 - residual;
        }

        return score;
    }

    /// <summary>16 个位置的 Paeth 残差，以 short 域表示（值域 −255..255，未取模）。</summary>
    private static Vector256<short> PaethHalf(ref byte current, ref byte previous, int index, int bytesPerPixel)
    {
        var a = V256.WidenLower(V256.LoadUnsafe(ref current, (nuint)(index - bytesPerPixel))).AsInt16();
        var b = V256.WidenLower(V256.LoadUnsafe(ref previous, (nuint)index)).AsInt16();
        var c = V256.WidenLower(V256.LoadUnsafe(ref previous, (nuint)(index - bytesPerPixel))).AsInt16();

        // p = a+b−c，于是 |p−a| = |b−c|、|p−b| = |a−c|、|p−c| = |a+b−2c|
        var pa = V256.Abs(V256.Subtract(b, c));
        var pb = V256.Abs(V256.Subtract(a, c));
        var pc = V256.Abs(V256.Subtract(V256.Subtract(V256.Add(a, b), c), c));

        var chooseA = V256.BitwiseAnd(V256.LessThanOrEqual(pa, pb), V256.LessThanOrEqual(pa, pc));
        var chooseB = V256.BitwiseAnd(V256.OnesComplement(chooseA), V256.LessThanOrEqual(pb, pc));
        var predictor = V256.ConditionalSelect(chooseA, a, V256.ConditionalSelect(chooseB, b, c));
        return V256.Subtract(V256.WidenLower(V256.LoadUnsafe(ref current, (nuint)index)).AsInt16(), predictor);
    }

    private static byte PaethPredict(int a, int b, int c)
    {
        var p = a + b - c;
        var pa = Math.Abs(p - a);
        var pb = Math.Abs(p - b);
        var pc = Math.Abs(p - c);
        return (byte)(pa <= pb && pa <= pc ? a : pb <= pc ? b : c);
    }

    /// <summary>残差按有符号字节取绝对值：负数按 256 − v 折算。</summary>
    private static Vector256<byte> ByteAbs(Vector256<byte> value)
    {
        // 掩码 0xFF 表示「视作负数」，abs = (v ^ mask) − mask 在字节域回绕即 256 − v
        var mask = V256.GreaterThan(value, V256.Create((byte)127));
        return V256.Subtract(V256.Xor(value, mask), mask);
    }

    private static void Accumulate(ref Vector256<uint> low, ref Vector256<uint> high, Vector256<byte> absolute)
    {
        var halves = V256.WidenLower(absolute);
        low = V256.Add(low, V256.WidenLower(halves));
        high = V256.Add(high, V256.WidenUpper(halves));
        var upper = V256.WidenUpper(absolute);
        low = V256.Add(low, V256.WidenLower(upper));
        high = V256.Add(high, V256.WidenUpper(upper));
    }

    private static long Horizontal(Vector256<uint> low, Vector256<uint> high) => V256.Sum(V256.Add(low, high));

    /// <summary>标量代价（行尾与不支持向量化的平台使用）。</summary>
    private static long SumAbs(ReadOnlySpan<byte> row)
    {
        long score = 0;
        if (V256.IsHardwareAccelerated && row.Length >= 32)
        {
            ref var rowRef = ref MemoryMarshal.GetReference(row);
            var accLo = Vector256<uint>.Zero;
            var accHi = Vector256<uint>.Zero;
            var index = 0;
            for (; index + 32 <= row.Length; index += 32)
            {
                Accumulate(ref accLo, ref accHi, ByteAbs(V256.LoadUnsafe(ref rowRef, (nuint)index)));
            }

            score = Horizontal(accLo, accHi);
            for (; index < row.Length; index++)
            {
                var value = row[index];
                score += value < 128 ? value : 256 - value;
            }

            return score;
        }

        foreach (var value in row) score += value < 128 ? value : 256 - value;
        return score;
    }
}
