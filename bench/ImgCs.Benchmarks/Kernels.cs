// 内核级沙盒用例（ADR-004 决策 6）：只用于阶段 2 的加速比准入，不作为端到端结论。

namespace ImgCs.Benchmarks;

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

internal static class PngPaethSeed
{
    public static void Fill(byte[] previous, byte[] current)
    {
        var random = new Random(7);
        random.NextBytes(previous);
        random.NextBytes(current);
    }
}

/// <summary>把一次内核调用包装成内核用例，供阶段 2 沙盒快速比对。</summary>
internal sealed class ActionKernelCase(string name, Action action) : IKernelCase
{
    public string KernelName { get; } = name;

    public void Run() => action();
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
