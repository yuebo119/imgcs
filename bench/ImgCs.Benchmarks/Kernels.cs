// 内核级沙盒用例（ADR-004 决策 6）：只用于阶段 2 的加速比准入，不作为端到端结论。
using ImgCs.Codecs.Jpeg.Kernels;

namespace ImgCs.Benchmarks;

/// <summary>IDCT 批处理标量路径：每轮 32 批 × 8 块。</summary>
internal sealed class IdctBatchScalarKernel : IKernelCase
{
    private readonly int[] _coefficients = new int[8 * 64];
    private readonly int[] _scratch = new int[64 * 8];
    private readonly byte[] _destination = new byte[8 * 8 * 8];

    public IdctBatchScalarKernel() => Fill(_coefficients);

    public string KernelName => "jpeg.idct.batch.scalar";

    public void Run()
    {
        for (var batch = 0; batch < 32; batch++)
        {
            Idct.TransformBatch8Scalar(_coefficients, 64, _scratch, _destination, 0, 64, 8);
        }
    }

    internal static void Fill(int[] coefficients)
    {
        var random = new Random(7);
        for (var i = 0; i < coefficients.Length; i++) coefficients[i] = random.Next(-1024, 1024);
    }
}

/// <summary>IDCT 批处理 Vector256 路径：同一输入、同一批数。</summary>
internal sealed class IdctBatchVector256Kernel : IKernelCase
{
    private readonly int[] _coefficients = new int[8 * 64];
    private readonly int[] _scratch = new int[64 * 8];
    private readonly byte[] _destination = new byte[8 * 8 * 8];

    public IdctBatchVector256Kernel() => IdctBatchScalarKernel.Fill(_coefficients);

    public string KernelName => "jpeg.idct.batch.vector256";

    public void Run()
    {
        for (var batch = 0; batch < 32; batch++)
        {
            Idct.TransformBatch8Vector256(_coefficients, 64, _scratch, _destination, 0, 64, 8);
        }
    }
}

/// <summary>快速整数 IDCT（Loeffler）：8 块标量调用，与矩阵法批量路径对比。</summary>
internal sealed class IdctFastKernel : IKernelCase
{
    private readonly int[] _coefficients = new int[8 * 64];
    private readonly int[] _scratch = new int[64];
    private readonly byte[] _destination = new byte[8 * 8 * 8];

    public IdctFastKernel() => IdctBatchScalarKernel.Fill(_coefficients);

    public string KernelName => "jpeg.idct.fast";

    public void Run()
    {
        for (var batch = 0; batch < 32; batch++)
        {
            for (var block = 0; block < 8; block++)
            {
                FastIdct.Transform(_coefficients.AsSpan(block * 64, 64), _scratch, _destination, block * 8, 64);
            }
        }
    }
}

/// <summary>FDCT：每轮 32 块（与编码器每 MCU 的亮度块数同量级）。</summary>
internal sealed class FdctKernel : IKernelCase
{
    internal static readonly byte[] Quant =
    [
        16, 11, 10, 16, 24, 40, 51, 61, 12, 12, 14, 19, 26, 58, 60, 55,
        14, 13, 16, 24, 40, 57, 69, 56, 14, 17, 22, 29, 51, 87, 80, 62,
        18, 22, 37, 56, 68, 109, 103, 77, 24, 35, 55, 64, 81, 104, 113, 92,
        49, 64, 78, 87, 103, 121, 120, 101, 72, 92, 95, 98, 112, 100, 103, 99,
    ];

    private readonly int[] _block = new int[64];
    private readonly int[] _scratch = new int[128];

    public FdctKernel() => Fill(_block);

    public string KernelName => "jpeg.fdct";

    public void Run()
    {
        for (var block = 0; block < 32; block++)
        {
            ImgCs.Codecs.Jpeg.Kernels.ForwardDct.Transform(_block, _scratch, Quant);
        }
    }

    internal static void Fill(int[] block)
    {
        var random = new Random(11);
        for (var i = 0; i < block.Length; i++) block[i] = random.Next(-128, 128);
    }
}

/// <summary>FDCT Vector256 路径：与标量同一输入、同一批数。</summary>
internal sealed class FdctVector256Kernel : IKernelCase
{
    private readonly int[] _block = new int[64];
    private readonly int[] _scratch = new int[128];

    public FdctVector256Kernel() => FdctKernel.Fill(_block);

    public string KernelName => "jpeg.fdct.vector256";

    public void Run()
    {
        for (var block = 0; block < 32; block++)
        {
            ImgCs.Codecs.Jpeg.Kernels.ForwardDct.TransformVector256(_block, _scratch, FdctKernel.Quant);
        }
    }
}

/// <summary>
/// PNG Paeth 形态对照：64 行各不相同的数据（491 KB 工作集），A 三态分支查表、B 生产掩码混合。
/// 每行数据必须不同——复用同一行会让分支预测器学会选择器分布，把误预测成本测成零（历史 4 次证伪即此形态）。
/// </summary>
internal sealed class PngPaethBranchKernel : IKernelCase
{
    private const int RowBytes = 7680;
    private readonly byte[] _current = new byte[64 * RowBytes];
    private readonly byte[] _previous = new byte[64 * RowBytes];
    private readonly byte[] _output = new byte[64 * RowBytes];

    public PngPaethBranchKernel() => PngPaethSeed.Fill(_previous, _current);

    public string KernelName => "png.paeth.branch";

    public void Run()
    {
        for (var row = 0; row < 64; row++)
        {
            var previous = row == 0
                ? _previous.AsSpan(0, RowBytes)
                : _output.AsSpan((row - 1) * RowBytes, RowBytes);
            ImgCs.Codecs.Png.Kernels.Unfilter.PaethTableBranch(
                _current.AsSpan(row * RowBytes, RowBytes), previous, _output.AsSpan(row * RowBytes, RowBytes));
        }
    }
}

internal sealed class PngPaethTableKernel : IKernelCase
{
    private const int RowBytes = 7680;
    private readonly byte[] _current = new byte[64 * RowBytes];
    private readonly byte[] _previous = new byte[64 * RowBytes];
    private readonly byte[] _output = new byte[64 * RowBytes];

    public PngPaethTableKernel() => PngPaethSeed.Fill(_previous, _current);

    public string KernelName => "png.paeth.table";

    public void Run()
    {
        for (var row = 0; row < 64; row++)
        {
            var previous = row == 0
                ? _previous.AsSpan(0, RowBytes)
                : _output.AsSpan((row - 1) * RowBytes, RowBytes);
            ImgCs.Codecs.Png.Kernels.Unfilter.Scalar(
                4, 4, _current.AsSpan(row * RowBytes, RowBytes), previous, _output.AsSpan(row * RowBytes, RowBytes));
        }
    }
}

/// <summary>形态对照：同一行重复 64 次（旧沙盒形态）——分支预测器会学会选择器分布。</summary>
internal sealed class PngPaethBranchReuseKernel : IKernelCase
{
    private readonly byte[] _current = new byte[7680];
    private readonly byte[] _previous = new byte[7680];
    private readonly byte[] _output = new byte[7680];

    public PngPaethBranchReuseKernel() => PngPaethSeed.Fill(_previous, _current);

    public string KernelName => "png.paeth.branch.reuse";

    public void Run()
    {
        for (var row = 0; row < 64; row++)
        {
            ImgCs.Codecs.Png.Kernels.Unfilter.PaethTableBranch(_current, _previous, _output);
        }
    }
}

internal sealed class PngPaethMaskReuseKernel : IKernelCase
{
    private readonly byte[] _current = new byte[7680];
    private readonly byte[] _previous = new byte[7680];
    private readonly byte[] _output = new byte[7680];

    public PngPaethMaskReuseKernel() => PngPaethSeed.Fill(_previous, _current);

    public string KernelName => "png.paeth.mask.reuse";

    public void Run()
    {
        for (var row = 0; row < 64; row++)
        {
            ImgCs.Codecs.Png.Kernels.Unfilter.Scalar(4, 4, _current, _previous, _output);
        }
    }
}

internal static class PngPaethSeed
{
    public static void Fill(byte[] previous, byte[] current)
    {
        var random = new Random(7);
        random.NextBytes(previous);
        random.NextBytes(current);
    }
}

/// <summary>IDCT 批处理 Vector128 路径：兼容档位的对照。</summary>
internal sealed class IdctBatchVector128Kernel : IKernelCase
{
    private readonly int[] _coefficients = new int[8 * 64];
    private readonly int[] _scratch = new int[64 * 8];
    private readonly byte[] _destination = new byte[8 * 8 * 8];

    public IdctBatchVector128Kernel() => IdctBatchScalarKernel.Fill(_coefficients);

    public string KernelName => "jpeg.idct.batch.vector128";

    public void Run()
    {
        for (var batch = 0; batch < 32; batch++)
        {
            Idct.TransformBatch8Vector128(_coefficients, 64, _scratch, _destination, 0, 64, 8);
        }
    }
}

/// <summary>把一次内核调用包装成内核用例，供阶段 2 沙盒快速比对。</summary>
internal sealed class ActionKernelCase(string name, Action action) : IKernelCase
{
    public string KernelName { get; } = name;

    public void Run() => action();
}

/// <summary>
/// JPEG 写位内核沙盒的三个变体：A 逐位（现状）、B 64 位累加器、C 64 位累加器 + 码字与振幅合并写。
/// 负载为真实量级的 AC 符号序列（码长 2–16、振幅 0–10 位），衡量同一输出字节数下的吞吐。
/// </summary>
internal static class JpegBitWriterVariants
{
    /// <summary>A：逐位累加（生产现状）。</summary>
    public static int WritePerBit(byte[] buffer, ReadOnlySpan<(int Code, int CodeBits, int Amp, int AmpBits)> symbols)
    {
        var position = 0;
        var accumulator = 0;
        var bitCount = 0;
        foreach (var (code, codeBits, amp, ampBits) in symbols)
        {
            for (var i = codeBits - 1; i >= 0; i--)
            {
                accumulator = (accumulator << 1) | ((code >> i) & 1);
                if (++bitCount == 8)
                {
                    var b = (byte)accumulator;
                    buffer[position++] = b;
                    if (b == 0xFF) buffer[position++] = 0x00;
                    accumulator = 0;
                    bitCount = 0;
                }
            }

            for (var i = ampBits - 1; i >= 0; i--)
            {
                accumulator = (accumulator << 1) | ((amp >> i) & 1);
                if (++bitCount == 8)
                {
                    var b = (byte)accumulator;
                    buffer[position++] = b;
                    if (b == 0xFF) buffer[position++] = 0x00;
                    accumulator = 0;
                    bitCount = 0;
                }
            }
        }

        return position;
    }

    /// <summary>B：64 位累加器，仍是两次 WriteBits。</summary>
    public static int WriteAccumulator(byte[] buffer, ReadOnlySpan<(int Code, int CodeBits, int Amp, int AmpBits)> symbols)
    {
        var position = 0;
        ulong accumulator = 0;
        var bitCount = 0;
        foreach (var (code, codeBits, amp, ampBits) in symbols)
        {
            WriteBits(buffer, ref position, ref accumulator, ref bitCount, code, codeBits);
            WriteBits(buffer, ref position, ref accumulator, ref bitCount, amp, ampBits);
        }

        return position;
    }

    /// <summary>C：把码字与振幅拼成一次写入。</summary>
    public static int WriteMerged(byte[] buffer, ReadOnlySpan<(int Code, int CodeBits, int Amp, int AmpBits)> symbols)
    {
        var position = 0;
        ulong accumulator = 0;
        var bitCount = 0;
        foreach (var (code, codeBits, amp, ampBits) in symbols)
        {
            var total = codeBits + ampBits;
            var merged = (code << ampBits) | (amp & ((1 << ampBits) - 1));
            WriteBits(buffer, ref position, ref accumulator, ref bitCount, merged, total);
        }

        return position;
    }

    /// <summary>
    /// D（BL-26 复活形态）：整块先收集码字与长度，再用紧凑循环批量落盘。
    /// 收集阶段无函数调用开销，落盘阶段 bits≥32 时一次写 4 字节（SWAR 查 0xFF）。
    /// </summary>
    public static int WriteBatchedBlocks(byte[] buffer, ReadOnlySpan<(int Code, int CodeBits, int Amp, int AmpBits)> symbols)
    {
        var position = 0;
        ulong accumulator = 0;
        var bitCount = 0;
        Span<ulong> merged = stackalloc ulong[64];
        Span<byte> lens = stackalloc byte[64];

        var index = 0;
        while (index < symbols.Length)
        {
            // 收集一个"块"：最多 64 个符号
            var count = 0;
            var limit = Math.Min(64, symbols.Length - index);
            for (var i = 0; i < limit; i++)
            {
                var (code, codeBits, amp, ampBits) = symbols[index + i];
                merged[count] = ((ulong)(uint)code << ampBits) | (uint)(amp & ((1 << ampBits) - 1));
                lens[count] = (byte)(codeBits + ampBits);
                count++;
            }

            index += limit;

            // 落盘：紧凑循环，bits>=32 时批量写 4 字节
            for (var i = 0; i < count; i++)
            {
                accumulator = (accumulator << lens[i]) | (merged[i] & ((1UL << lens[i]) - 1));
                bitCount += lens[i];
                while (bitCount >= 32)
                {
                    bitCount -= 32;
                    var word = (uint)(accumulator >> bitCount);
                    // 零字节检测：word 的 0xFF 字节取反后为 0x00
                    var inverted = ~word;
                    if (((inverted - 0x01010101u) & ~inverted & 0x80808080u) == 0)
                    {
                        buffer[position] = (byte)(word >> 24);
                        buffer[position + 1] = (byte)(word >> 16);
                        buffer[position + 2] = (byte)(word >> 8);
                        buffer[position + 3] = (byte)word;
                        position += 4;
                    }
                    else
                    {
                        for (var shift = 24; shift >= 0; shift -= 8)
                        {
                            var b = (byte)(word >> shift);
                            buffer[position++] = b;
                            if (b == 0xFF) buffer[position++] = 0x00;
                        }
                    }
                }
            }
        }

        while (bitCount >= 8)
        {
            bitCount -= 8;
            var b = (byte)(accumulator >> bitCount);
            buffer[position++] = b;
            if (b == 0xFF) buffer[position++] = 0x00;
        }

        return position;
    }

    private static void WriteBits(byte[] buffer, ref int position, ref ulong accumulator, ref int bitCount, int value, int count)
    {
        if (count == 0) return;
        accumulator = (accumulator << count) | ((uint)value & ((1u << count) - 1));
        bitCount += count;
        while (bitCount >= 8)
        {
            bitCount -= 8;
            var b = (byte)(accumulator >> bitCount);
            buffer[position++] = b;
            if (b == 0xFF) buffer[position++] = 0x00;
        }
    }
}

/// <summary>
/// JPEG FDCT 量化的 magic 除法沙盒：把 `/ quant` 换成 `(c * m) >> shift`，
/// m 按「对 |n| &lt; 2048 全范围精确」搜索得到（DCT 系数 8 位输入下 |c| &lt; ~1100）。
/// </summary>
internal static class JpegFdctMagic
{
    private const int Shift = 20;
    private const int ProbeLimit = 2048;

    /// <summary>m[q] 使 (n * m) >> Shift == n / q 对所有 |n| &lt; ProbeLimit 成立。</summary>
    public static readonly int[] Magic = BuildMagic();

    /// <summary>构建期的精确性缺陷计数（应为 0）。</summary>
    public static readonly int BuildFailures = CheckMagic();

    private static int[] BuildMagic()
    {
        var table = new int[256];
        for (var q = 1; q <= 255; q++)
        {
            var m = (1 << Shift) / q + 1;
            while (!IsExact(m, q)) m++;
            table[q] = m;
        }

        return table;
    }

    private static bool IsExact(int m, int q)
    {
        for (var n = 0; n < ProbeLimit; n++)
        {
            if (((long)n * m >> Shift) != n / q) return false;
        }

        return true;
    }

    private static int CheckMagic()
    {
        var failures = 0;
        for (var q = 1; q <= 255; q++)
        {
            for (var n = 0; n < ProbeLimit; n++)
            {
                if (((long)n * Magic[q] >> Shift) != n / q) failures++;
            }
        }

        return failures;
    }

    /// <summary>与生产 TransformVector256 相同，仅量化改为 magic 乘法。</summary>
    public static void Transform(int[] block, int[] scratch, byte[] quantZigZag)
    {
        Span<int> lanes = stackalloc int[8];
        Span<long> sums = stackalloc long[8];
        Span<long> lowLanes = stackalloc long[4];
        Span<long> highLanes = stackalloc long[4];

        for (var y = 0; y < 8; y++)
        {
            var rowBase = y * 8;
            var accumulators = System.Runtime.Intrinsics.Vector256<int>.Zero;
            for (var x = 0; x < 8; x++)
            {
                var value = System.Runtime.Intrinsics.Vector256.Create(block[rowBase + x]);
                var matrixRow = System.Runtime.Intrinsics.Vector256.Create<int>(ImgCs.Codecs.Jpeg.Kernels.ForwardDct.Matrix.AsSpan(x * 8, 8));
                accumulators = System.Runtime.Intrinsics.Vector256.Add(accumulators, System.Runtime.Intrinsics.Vector256.Multiply(value, matrixRow));
            }

            System.Runtime.Intrinsics.Vector256.StoreUnsafe(accumulators, ref System.Runtime.InteropServices.MemoryMarshal.GetReference(lanes));
            for (var u = 0; u < 8; u++) scratch[rowBase + u] = lanes[u];
        }

        for (var v = 0; v < 8; v++)
        {
            var lowSum = System.Runtime.Intrinsics.Vector256<long>.Zero;
            var highSum = System.Runtime.Intrinsics.Vector256<long>.Zero;
            for (var y = 0; y < 8; y++)
            {
                var row = System.Runtime.Intrinsics.Vector256.Create<int>(scratch.AsSpan(y * 8, 8));
                var factor = System.Runtime.Intrinsics.Vector256.Create((long)ImgCs.Codecs.Jpeg.Kernels.ForwardDct.Matrix[y * 8 + v]);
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
                var coefficient = RoundShift(sums[u]);
                var q = quantZigZag[ImgCs.Codecs.Jpeg.Kernels.ForwardDct.NaturalToZigZag[outputRow + u]];
                block[outputRow + u] = QuantizeMagic(coefficient, q);
            }
        }
    }

    private static int RoundShift(long sum) => sum >= 0 ? (int)((sum + (1L << 33)) >> 34) : -(int)((-sum + (1L << 33)) >> 34);

    private static int QuantizeMagic(int coefficient, int quant)
    {
        if (quant == 0) return coefficient;
        var m = Magic[quant];
        return coefficient >= 0
            ? (int)(((long)(coefficient + quant / 2) * m) >> Shift)
            : -(int)(((long)(-coefficient + quant / 2) * m) >> Shift);
    }
}

/// <summary>
/// VP8L 前缀码快表「位宽容度」沙盒：同一码表与位流，对比 8 / 12 / 16 位快表的解码吞吐。
/// 16 位覆盖 VP8L 最长码（15 位）即完全消除慢路径；12 位是内存与命中率的折中。
/// </summary>
internal static class Vp8lHuffmanWide
{
    public sealed class Table
    {
        public int[] Counts = new int[16];
        public int[] FirstCode = new int[16];
        public int[] FirstSymbol = new int[16];
        public int[] Symbols = [];
        public uint[] Fast = [];
        public int FastBits;
    }

    public static Table Build(byte[] codeLengths, int fastBits)
    {
        var counts = new int[16];
        foreach (var length in codeLengths)
        {
            if (length != 0) counts[length]++;
        }

        var firstCode = new int[16];
        var firstSymbol = new int[16];
        var code = 0;
        var index = 0;
        for (var length = 1; length <= 15; length++)
        {
            firstCode[length] = code;
            firstSymbol[length] = index;
            code = (code + counts[length]) << 1;
            index += counts[length];
        }

        var symbols = new List<int>(index);
        for (var length = 1; length <= 15; length++)
        {
            for (var s = 0; s < codeLengths.Length; s++)
            {
                if (codeLengths[s] == length) symbols.Add(s);
            }
        }

        var fast = new uint[1 << fastBits];
        var next = new int[16];
        Array.Copy(firstCode, next, 16);
        for (var s = 0; s < codeLengths.Length; s++)
        {
            var length = codeLengths[s];
            if (length == 0 || length > fastBits) continue;
            var canonical = next[length]++;
            var reversed = Reverse(canonical, length);
            var entry = (uint)s | ((uint)length << 16);
            for (var fill = 0; fill < (1 << (fastBits - length)); fill++)
            {
                fast[reversed | (fill << length)] = entry;
            }
        }

        return new Table
        {
            Counts = counts,
            FirstCode = firstCode,
            FirstSymbol = firstSymbol,
            Symbols = [.. symbols],
            Fast = fast,
            FastBits = fastBits,
        };
    }

    private static int Reverse(int value, int bits)
    {
        var result = 0;
        for (var i = 0; i < bits; i++)
        {
            result = (result << 1) | (value & 1);
            value >>= 1;
        }

        return result;
    }

    public static int Decode(Table table, byte[] data, int count)
    {
        var reader = new ImgCs.Codecs.Webp.Vp8lBitReader(data);
        var sum = 0;
        for (var i = 0; i < count; i++)
        {
            if (!reader.TryPeekBits(table.FastBits, out var raw)) break;
            var entry = table.Fast[raw];
            if (entry != 0)
            {
                reader.Consume((int)(entry >> 16));
                sum += (int)(entry & 0xFFFF);
                continue;
            }

            var acc = 0;
            var hit = 0;
            for (var length = 1; length <= 15; length++)
            {
                if (!reader.TryReadBit(out var bit)) break;
                acc = (acc << 1) | bit;
                var limit = table.FirstCode[length] + table.Counts[length];
                if (acc < limit)
                {
                    var idx = table.FirstSymbol[length] + acc - table.FirstCode[length];
                    if (idx < table.Symbols.Length) hit = table.Symbols[idx];
                    break;
                }
            }

            sum += hit;
        }

        return sum;
    }
}
