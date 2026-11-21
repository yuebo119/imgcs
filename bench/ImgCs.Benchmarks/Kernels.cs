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

/// <summary>PNG Paeth：分支版 vs 差值查表版，64 行 × 7680 B。</summary>
internal sealed class PngPaethBranchKernel : IKernelCase
{
    private readonly byte[] _current = new byte[7680];
    private readonly byte[] _previous = new byte[7680];
    private readonly byte[] _output = new byte[7680];

    public PngPaethBranchKernel() => PngPaethSeed.Fill(_previous, _current);

    public string KernelName => "png.paeth.branch";

    public void Run()
    {
        for (var row = 0; row < 64; row++)
        {
            ImgCs.Codecs.Png.Kernels.Unfilter.Scalar(4, 4, _current, _previous, _output);
        }
    }
}

internal sealed class PngPaethTableKernel : IKernelCase
{
    private readonly byte[] _current = new byte[7680];
    private readonly byte[] _previous = new byte[7680];
    private readonly byte[] _output = new byte[7680];

    public PngPaethTableKernel() => PngPaethSeed.Fill(_previous, _current);

    public string KernelName => "png.paeth.table";

    public void Run()
    {
        for (var row = 0; row < 64; row++)
        {
            ImgCs.Codecs.Png.Kernels.Unfilter.PaethTable(_current, _previous, _output);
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
