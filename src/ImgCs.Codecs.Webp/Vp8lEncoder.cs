// WebP 无损编码（VP8L）：首版不做变换、不用颜色缓存与回溯，单前缀组、字面量编码。
// 依据 VP8L 规范：LSB 位流、规范前缀码、普通/简单码长编码。
// 按职责分片：本文件承载诊断状态、工作区类型、入口与像素前置；
// 主编码循环、预测残差、写出与码表构建分别在 .Core.cs / .Predict.cs / .Write.cs / .CodeTable.cs。
using System.Buffers;
using ImgCs.Core;
using ImgCs.Primitives.Memory;
using ImgCs.Core.Simd;

namespace ImgCs.Codecs.Webp;

internal static partial class Vp8lEncoder
{
    /// <summary>
    /// T-F07：编码顶层缓冲的局部池。共享两级池最高 16 MB 档；1080p 无损载荷上界
    /// （width×height×6 + 1 KB ≈ 12.4 MB）在档内，但容器层上界（×8 + 1 KB ≈ 16.6 MB）
    /// 超过 16 MB 档、每轮直分配；4K 两者均超档。局部池 64 MiB × 2 块覆盖 4K，
    /// 溢出请求直分配并计数。
    /// </summary>
    internal static readonly ArrayPool<byte> LargePool = ArrayPool<byte>.Create(64 << 20, 2);

    private static long _largePoolOverflow;

    /// <summary>局部池溢出计数（超过 64 MiB 上限、走了直分配的请求数；测试用）。</summary>
    internal static long LargePoolOverflow => Interlocked.Read(ref _largePoolOverflow);

    internal static byte[] RentLarge(int size)
    {
        if (size > 64 << 20)
        {
            Interlocked.Increment(ref _largePoolOverflow);
            return new byte[size];
        }

        return LargePool.Rent(size);
    }

    /// <summary>
    /// 诊断开关：模式选择的代价累加（4 通道 abs 和）走 16 位 SIMD 累加器时置 false 回到标量，
    /// 仅供 <c>--kernel webp-cost-ab</c> 同进程交替对比。生产恒为 true。
    /// 依据：模式选择段占 WebP-lossless enc 43-58%（--kernel webp-stat），其内循环每像素的
    /// cost 累加是 4 次 WrappedDelta（and + cmp + 条件减 + add），可被 PABSW 一批替代。
    /// </summary>
    internal static bool CostSimd = SimdCaps.Ssse3;

    /// <summary>
    /// 诊断开关：L 模式获胜时用第一遍已算的 delta 作残差、跳过第二遍整块重算，置 false
    /// 回到恒重算，仅供 <c>--kernel webp-cost-ab</c> 同进程交替对比。生产恒为 true。
    /// 依据：--kernel webp-stat 实测 L 获胜占 82.0%（UiLow）/ 89.5%（PhotoLike），
    /// 第二遍残差段比模式选择段大 1.8-2.1 倍。
    /// </summary>
    internal static bool CacheResidual = true;

    /// <summary>
    /// 诊断开关：把模式选择后的第二遍残差计算（全块 PredictAt + Subtract）单独计时，
    /// 生产恒为 false（零默认路径开销），仅供 <c>--kernel webp-stat</c> 归因。
    /// 存在理由：第二遍与第一遍的候选试预测算的是同一批 delta，「缓存第一遍结果」
    /// 候选需要先知道它占模式选择段的比例。
    /// </summary>
    internal static bool ProfileResidual;

    /// <summary>诊断：第二遍残差计算的累计耗时（ms，仅 <see cref="ProfileResidual"/> 为 true 时填充）。</summary>
    internal static double LastResidualMs;

    /// <summary>诊断：获胜模式直方图（仅 <see cref="ProfileResidual"/> 为 true 时填充；L=1 / T=2 / Avg=7 / Select=11）。</summary>
    internal static readonly int[] BestModeHist = new int[16];

    /// <summary>
    /// 诊断开关：把 EncodeCore 拆成模式选择 / 指令生成（LZ77 匹配）/ 频率码表与位写入三段累计，
    /// 生产恒为 false（零默认路径开销），仅供 <c>--kernel webp-stat</c> 归因。
    /// 存在理由：模式选择与第二遍残差已优化（段级 1.47× + 2.08×），剩余段（指令生成与位写入）
    /// 的当前权重未经拆分验证。
    /// </summary>
    internal static bool ProfilePhase;

    /// <summary>EncodeCore 三段累计（仅 <see cref="ProfilePhase"/> 为 true 时填充；双形态两次调用累加）。</summary>
    internal static (double SelectMs, double MatchMs, double BitMs) LastPhaseSplit;

    /// <summary>诊断：指令条数与像素数（仅 <see cref="ProfilePhase"/> 为 true 时填充，定位计时区间）。</summary>
    internal static (int Instructions, int Pixels) LastInstructionCount;

    /// <summary>诊断：把计时戳差转成 ms（仅 <see cref="ProfilePhase"/> 为 true 时调用）。</summary>
    private static double PhaseTick(long start) => (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;

    internal static List<string>? Log;
    internal static (int Literals, int Runs, int Widths, int Hashes) LastStats;

    /// <summary>诊断：逐块预测模式选择的耗时（ms），占总耗时的大头之一。</summary>
    internal static double LastSelectMs;

    /// <summary>逐块预测模式（诊断用）：块行优先的每块模式号。非 null 时记录。</summary>
    internal static int[]? LastPredictorModeGrid;

    /// <summary>诊断开关：false 时调色板打包退回逐像素字典查找 + 除取模（T-F09 A/B 对照用）。</summary>
    internal static bool IndexPrebuildEnabled = true;

    /// <summary>内存归因（诊断用）：非 null 时按段记录线程分配字节增量。</summary>
    internal static List<(string Label, long Bytes)>? AllocTrace;

    /// <summary>双形态共用的编码工作区。两遍都整幅写同一组数组，跨遍复用省掉一整套整帧缓冲。
    /// 只在预测残差路径上有收益（调色板路径第一遍即短路），因此按需惰性分配。</summary>
    internal sealed class EncodeScratch
    {
        public int[]? HashHead;
        public uint[]? Residual;

        /// <summary>ARGB 像素工作数组（RGBA→ARGB 转换结果，PreparePixels 产出）。</summary>
        public uint[]? Pixels;

        /// <summary>颜色计数表与调色板（≤256 色时使用），跨调用 Clear 保留容量。</summary>
        public Dictionary<uint, int>? ColorToIndex;
        public List<uint>? Palette;

        /// <summary>调色板索引（T-F09）：建表时同步写入，主循环不再查字典。</summary>
        public byte[]? Indices;

        /// <summary>指令流缓冲。第二遍 Clear 后沿用第一遍的容量，省掉整段列表的重复增长。</summary>
        public List<int>? Instructions;

        /// <summary>Huffman 码表构建的临时区（符号集/节点表/优先队列/深度/排序缓冲）。</summary>
        public HuffmanScratch? Huffman;

        /// <summary>逐块预测模式（每块一条，编码两遍共用）与稀疏遍赢家提示。</summary>
        public List<uint>? PredictorModes;
        public int[]? SelectedModes;
    }

    /// <summary>Huffman 码表构建的可复用临时区：每张表的 codes/lengths 仍独立分配
    /// （进入返回实例，并在写出阶段与其他码表同时使用），只复用纯临时容器。</summary>
    internal sealed class HuffmanScratch
    {
        public List<int>? Symbols;
        public List<(long Weight, int Left, int Right, int Symbol)>? Nodes;
        public List<(int Symbol, int ExtraBits, int ExtraValue)>? Rle;
        public PriorityQueue<int, long>? Queue;
        public int[]? Depths;
        public int[]? Ordered;
        public Stack<(int Node, int Depth)>? Walk;
    }

    /// <summary>跨遍复用工作区的开关（默认开）。关掉即退回「每遍各分配一整套」的旧行为，
    /// 用于核对两条路径的产物逐字节一致。</summary>
    internal static bool ReuseScratch = true;

    /// <summary>
    /// 跨调用复用的工作区单槽（ADR-003：编码器内部缓冲不随调用次数重复分配）。
    /// 单线程口径（C-13）；ThreadStatic 让并发调用各自独立，不共享可变状态。
    /// 尺寸变大时旧数组容量不足，由 EncodeCore 按长度检查替换；容量只增不减，
    /// 驻留量以本线程遇到的最大编码尺寸为界。
    /// </summary>
    [ThreadStatic]
    private static EncodeScratch? _scratchCache;

    private static long AllocNow() => AllocTrace is null ? 0 : GC.GetAllocatedBytesForCurrentThread();

    private static void AllocMark(string label, ref long start)
    {
        if (AllocTrace is null) return;
        var now = GC.GetAllocatedBytesForCurrentThread();
        AllocTrace.Add((label, now - start));
        start = now;
    }

    public static bool TryEncode(ReadOnlySpan<byte> rgba, int width, int height, int stride, Span<byte> destination, out int bytesWritten, out EncodeError error, WebpLosslessEffort effort = WebpLosslessEffort.Default)
    {
        bytesWritten = 0;
        // 双搜索形态取体积小：稀疏幅度（步长 2 抽样 + 圆周绝对差，行结构语料优）与
        // 稠密匹配（全采样 + 不可匹配判据，撕裂敏感语料优）。两种形态的最优方向随内容
        // 而变（webp-pmode 四组合实测：UiLow 只认稠密、PhotoLike 只认稀疏），按结果选择
        // 而非按假设选择。palette 路径与判据无关，第一遍命中即短路。
        var grid = LastPredictorModeGrid;
        LastPredictorModeGrid = null;
        var buffer = RentLarge(checked(width * height * 6) + 1024);
        var allocStart = AllocNow();
        var scratch = ReuseScratch ? _scratchCache ??= new EncodeScratch() : null;
        if (scratch is not null)
        {
            scratch.Huffman ??= new HuffmanScratch();
            scratch.PredictorModes ??= new List<uint>();
        }
        try
        {
            var prepared = PreparePixels(rgba, width, height, stride, scratch);
            AllocMark("prepare", ref allocStart);
            // effort（ADR-035，IR-18）：Fast 单遍（稀疏形态）；Default 双形态四模式；High 稠密遍试全 14 模式。
            // 单模式 L 的码表更小、体积可能反而低于四模式，故 Fast 不改候选集，只省掉稠密遍。
            const int sparseCandidates = 0;
            var okSparse = EncodeCore(rgba, width, height, stride, prepared, buffer, useMatch: false, step: 2, out var sparseBytes, out error, out var usedPredictor, out var sparseModes, null, scratch, sparseCandidates);
            AllocMark("pass-sparse", ref allocStart);
            if (!okSparse) return false; // 尺寸/缓冲类失败与形态无关，临时缓冲按上界租用不会触发 BufferTooSmall

            if (!usedPredictor || effort == WebpLosslessEffort.Fast)
            {
                if (destination.Length < sparseBytes)
                {
                    bytesWritten = sparseBytes;
                    error = EncodeError.DestinationTooSmall;
                    return false;
                }

                buffer.AsSpan(0, sparseBytes).CopyTo(destination);
                bytesWritten = sparseBytes;
                return true;
            }

            LastPredictorModeGrid = grid;
            // effort（ADR-035，IR-18）：Default 的稠密遍按稀疏赢家收窄候选；High 再跑一遍全四模式取更小者。
            // 全 14 模式实测体积反增（模式码表开销），不作 High 档；候选更多也不保证更小，
            // 因此 High 用「两遍稠密取 min」保证体积不劣于 Default。
            const int denseCandidates = 0;
            var okDense = EncodeCore(rgba, width, height, stride, prepared, destination, useMatch: true, step: 1, out var denseBytes, out error, out _, out _, sparseModes, scratch, denseCandidates);
            AllocMark("pass-dense", ref allocStart);
            if (effort == WebpLosslessEffort.High)
            {
                var wideBuffer = RentLarge(checked(width * height * 6) + 1024);
                try
                {
                    var okWide = EncodeCore(rgba, width, height, stride, prepared, wideBuffer, useMatch: true, step: 1, out var wideBytes, out _, out _, out _, null, scratch, denseCandidates);
                    if (okWide && (!okDense || wideBytes < denseBytes))
                    {
                        denseBytes = wideBytes;
                        okDense = true;
                        if (destination.Length < wideBytes)
                        {
                            bytesWritten = wideBytes;
                            error = EncodeError.DestinationTooSmall;
                            return false;
                        }

                        wideBuffer.AsSpan(0, wideBytes).CopyTo(destination);
                    }
                }
                finally
                {
                    LargePool.Return(wideBuffer);
                }
            }

            if (okDense && denseBytes <= sparseBytes)
            {
                bytesWritten = denseBytes;
                return true;
            }

            // 稠密形态不占优（或目标缓冲放不下稠密产物但放得下稀疏产物）：落稀疏形态
            if (destination.Length < sparseBytes)
            {
                bytesWritten = sparseBytes;
                error = EncodeError.DestinationTooSmall;
                return false;
            }

            buffer.AsSpan(0, sparseBytes).CopyTo(destination);
            bytesWritten = sparseBytes;
            error = EncodeError.None;
            return true;
        }
        finally
        {
            LastPredictorModeGrid = grid;
            LargePool.Return(buffer);
        }
    }

    /// <summary>像素域公共前置（双形态共用）：RGBA8 → ARGB 数组、alpha 使用位、颜色计数（>256 早停）。
    /// 传 scratch 时数组与容器跨调用复用，尺寸变大按长度检查替换。</summary>
    private static (uint[] Pixels, bool AlphaUsed, Dictionary<uint, int> ColorToIndex, List<uint> Palette, byte[] Indices) PreparePixels(ReadOnlySpan<byte> rgba, int width, int height, int stride, EncodeScratch? scratch = null)
    {
        var pixelCount = checked(width * height);
        uint[] pixels;
        if (scratch is not null)
        {
            if (scratch.Pixels is { } cachedPixels && cachedPixels.Length >= pixelCount) pixels = cachedPixels;
            else scratch.Pixels = pixels = new uint[pixelCount];
        }
        else
        {
            pixels = new uint[pixelCount];
        }

        // 每个像素位置都会被覆写，无需清零；复用大数组时尾部残留不在 [0, pixelCount) 访问范围内
        var alphaUsed = false;
        for (var y = 0; y < height; y++)
        {
            var row = rgba.Slice(y * stride, width * 4);
            for (var x = 0; x < width; x++)
            {
                var offset = x * 4;
                var argb = (uint)(row[offset + 3] << 24 | row[offset] << 16 | row[offset + 1] << 8 | row[offset + 2]);
                pixels[y * width + x] = argb;
                if (row[offset + 3] != 255) alphaUsed = true;
            }
        }

        // 颜色索引变换：≤256 色时编码调色板 + 索引流（低熵图像体积从数百 KB 降到 KB 级）
        var colorToIndex = scratch is null ? new Dictionary<uint, int>() : scratch.ColorToIndex ??= new Dictionary<uint, int>();
        var palette = scratch is null ? new List<uint>() : scratch.Palette ??= new List<uint>();
        var indices = scratch is null
            ? new byte[pixelCount]
            : scratch.Indices is { } cachedIndices && cachedIndices.Length >= pixelCount
                ? cachedIndices
                : scratch.Indices = new byte[pixelCount];
        colorToIndex.Clear();
        palette.Clear();
        // T-F09：建表时同步写索引（每个像素的索引在首次出现时即确定）。
        // 超过 256 色即 break，索引数组只写了前缀；此时走残差路径，不读该数组。
        var indexCount = 0;
        foreach (var pixel in pixels.AsSpan(0, pixelCount))
        {
            if (!colorToIndex.TryGetValue(pixel, out var index))
            {
                index = palette.Count;
                colorToIndex[pixel] = index;
                palette.Add(pixel);
                if (palette.Count > 256) break;
            }

            indices[indexCount++] = (byte)index;
        }

        return (pixels, alphaUsed, colorToIndex, palette, indices);
    }
}
