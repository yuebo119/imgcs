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
