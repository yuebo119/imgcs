// WebP 无损编码（VP8L）：首版不做变换、不用颜色缓存与回溯，单前缀组、字面量编码。
// 依据 VP8L 规范：LSB 位流、规范前缀码、普通/简单码长编码。
using System.Buffers;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using ImgCs.Core.Memory;

namespace ImgCs.Codecs.Webp;

internal static class Vp8lEncoder
{
    /// <summary>
    /// 诊断开关：模式选择的代价累加（4 通道 abs 和）走 16 位 SIMD 累加器时置 false 回到标量，
    /// 仅供 <c>--kernel webp-cost-ab</c> 同进程交替对比。生产恒为 true。
    /// 依据：模式选择段占 WebP-lossless enc 43-58%（--kernel webp-stat），其内循环每像素的
    /// cost 累加是 4 次 WrappedDelta（and + cmp + 条件减 + add），可被 PABSW 一批替代。
    /// </summary>
    internal static bool CostSimd = Ssse3.IsSupported;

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

    /// <summary>字面量轨迹（诊断用）：每个字面量的 (mainPixels 位置, 残差值)。非 null 时逐条记录。</summary>
    internal static List<(int Position, uint Value)>? LiteralTrace;

    /// <summary>指令轨迹（诊断用）：每条指令的 (类型, 位置, 长度, 距离)。非 null 时逐条记录；类型 0/1/2/4 同 instructions 首项。</summary>
    internal static List<(int Type, int Pos, int Len, int Dist)>? InstructionTrace;

    /// <summary>最后一遍编码的匹配域快照（诊断用）：mainPixels 引用与宽度，供重放对拍。</summary>
    internal static uint[]? LastMainPixels;
    internal static int LastMainWidth;

    /// <summary>逐块预测模式（诊断用）：块行优先的每块模式号。非 null 时记录。</summary>
    internal static int[]? LastPredictorModeGrid;

    /// <summary>内存归因（诊断用）：非 null 时按段记录线程分配字节增量。</summary>
    internal static List<(string Label, long Bytes)>? AllocTrace;

    /// <summary>双形态共用的编码工作区。两遍都整幅写同一组数组，跨遍复用省掉一整套整帧缓冲。
    /// 只在预测残差路径上有收益（调色板路径第一遍即短路），因此按需惰性分配。</summary>
    internal sealed class EncodeScratch
    {
        public int[]? HashHead;
        public int[]? HashPrev;
        public uint[]? Residual;

        /// <summary>ARGB 像素工作数组（RGBA→ARGB 转换结果，PreparePixels 产出）。</summary>
        public uint[]? Pixels;

        /// <summary>颜色计数表与调色板（≤256 色时使用），跨调用 Clear 保留容量。</summary>
        public Dictionary<uint, int>? ColorToIndex;
        public List<uint>? Palette;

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

    public static bool TryEncode(ReadOnlySpan<byte> rgba, int width, int height, int stride, Span<byte> destination, out int bytesWritten, out EncodeError error)
        => TryEncode(rgba, width, height, stride, destination, hashChainDepth: 1, out bytesWritten, out error);

    /// <summary>哈希链深度可配的编码入口：深度 1 等价单槽（历史行为）；沙盒用它扫描深度对体积的影响。</summary>
    internal static bool TryEncode(ReadOnlySpan<byte> rgba, int width, int height, int stride, Span<byte> destination, int hashChainDepth, out int bytesWritten, out EncodeError error)
    {
        bytesWritten = 0;
        // 双搜索形态取体积小：稀疏幅度（步长 2 抽样 + 圆周绝对差，行结构语料优）与
        // 稠密匹配（全采样 + 不可匹配判据，撕裂敏感语料优）。两种形态的最优方向随内容
        // 而变（webp-pmode 四组合实测：UiLow 只认稠密、PhotoLike 只认稀疏），按结果选择
        // 而非按假设选择。palette 路径与判据无关，第一遍命中即短路。
        // 诊断字段只反映第二遍（稠密）；探针看单形态走 TryEncodeSingle。
        var trace = LiteralTrace;
        var grid = LastPredictorModeGrid;
        LiteralTrace = null;
        LastPredictorModeGrid = null;
        var buffer = BufferPool.Rent(checked(width * height * 6) + 1024);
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
            var okSparse = EncodeCore(rgba, width, height, stride, prepared, buffer, hashChainDepth, useMatch: false, step: 2, out var sparseBytes, out error, out var usedPredictor, out var sparseModes, null, scratch);
            AllocMark("pass-sparse", ref allocStart);
            if (!okSparse) return false; // 尺寸/缓冲类失败与形态无关，临时缓冲按上界租用不会触发 BufferTooSmall

            if (!usedPredictor)
            {
                if (destination.Length < sparseBytes)
                {
                    bytesWritten = sparseBytes;
                    error = EncodeError.BufferTooSmall;
                    return false;
                }

                buffer.AsSpan(0, sparseBytes).CopyTo(destination);
                bytesWritten = sparseBytes;
                return true;
            }

            LiteralTrace = trace;
            LastPredictorModeGrid = grid;
            var okDense = EncodeCore(rgba, width, height, stride, prepared, destination, hashChainDepth, useMatch: true, step: 1, out var denseBytes, out error, out _, out _, sparseModes, scratch);
            AllocMark("pass-dense", ref allocStart);
            if (okDense && denseBytes <= sparseBytes)
            {
                bytesWritten = denseBytes;
                return true;
            }

            // 稠密形态不占优（或目标缓冲放不下稠密产物但放得下稀疏产物）：落稀疏形态
            if (destination.Length < sparseBytes)
            {
                bytesWritten = sparseBytes;
                error = EncodeError.BufferTooSmall;
                return false;
            }

            buffer.AsSpan(0, sparseBytes).CopyTo(destination);
            bytesWritten = sparseBytes;
            error = EncodeError.None;
            return true;
        }
        finally
        {
            LiteralTrace = trace;
            LastPredictorModeGrid = grid;
            BufferPool.Return(buffer);
        }
    }

    /// <summary>单搜索形态编码（探针用）：判据与抽样步长的实验入口，不参与双跑选择。</summary>
    internal static bool TryEncodeSingle(ReadOnlySpan<byte> rgba, int width, int height, int stride, Span<byte> destination, int hashChainDepth, bool useMatch, int step, out int bytesWritten, out EncodeError error)
        => EncodeCore(rgba, width, height, stride, destination, hashChainDepth, useMatch, step, out bytesWritten, out error, out _);

    /// <summary>像素域公共前置（双形态共用）：RGBA8 → ARGB 数组、alpha 使用位、颜色计数（>256 早停）。
    /// 传 scratch 时数组与容器跨调用复用，尺寸变大按长度检查替换。</summary>
    private static (uint[] Pixels, bool AlphaUsed, Dictionary<uint, int> ColorToIndex, List<uint> Palette) PreparePixels(ReadOnlySpan<byte> rgba, int width, int height, int stride, EncodeScratch? scratch = null)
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
        colorToIndex.Clear();
        palette.Clear();
        foreach (var pixel in pixels.AsSpan(0, pixelCount))
        {
            if (colorToIndex.ContainsKey(pixel)) continue;
            colorToIndex[pixel] = palette.Count;
            palette.Add(pixel);
            if (palette.Count > 256) break;
        }

        return (pixels, alphaUsed, colorToIndex, palette);
    }

    private static bool EncodeCore(ReadOnlySpan<byte> rgba, int width, int height, int stride, Span<byte> destination, int hashChainDepth, bool useMatch, int step, out int bytesWritten, out EncodeError error, out bool usedPredictor)
        => EncodeCore(rgba, width, height, stride, null, destination, hashChainDepth, useMatch, step, out bytesWritten, out error, out usedPredictor, out _, null);

    private static bool EncodeCore(ReadOnlySpan<byte> rgba, int width, int height, int stride, (uint[] Pixels, bool AlphaUsed, Dictionary<uint, int> ColorToIndex, List<uint> Palette)? prepared, Span<byte> destination, int hashChainDepth, bool useMatch, int step, out int bytesWritten, out EncodeError error, out bool usedPredictor, out int[]? selectedModes, int[]? perBlockHint, EncodeScratch? scratch = null)
    {
        bytesWritten = 0;
        error = EncodeError.None;
        usedPredictor = false;
        selectedModes = null;
        var phaseStamp = ProfilePhase ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;

        if (width is < 1 or > 16384 || height is < 1 or > 16384)
        {
            error = EncodeError.DimensionTooLarge;
            return false;
        }

        var allocStart = AllocNow();
        var preparedPixels = prepared ?? PreparePixels(rgba, width, height, stride, scratch);
        AllocMark("prepare(inner)", ref allocStart);
        var pixels = preparedPixels.Pixels;
        var alphaUsed = preparedPixels.AlphaUsed;
        var colorToIndex = preparedPixels.ColorToIndex;
        var palette = preparedPixels.Palette;

        uint[] mainPixels;
        int mainWidth;
        List<uint>? paletteDeltas = null;
        List<uint>? predictorModes = null;
        const int predictorBits = 4;
        if (palette.Count <= 256)
        {
            var tableSize = palette.Count;
            var widthBits = tableSize <= 2 ? 3 : tableSize <= 4 ? 2 : tableSize <= 16 ? 1 : 0;
            var bundle = 1 << widthBits;
            var bitsPerIndex = 8 >> widthBits;
            mainWidth = (width + bundle - 1) / bundle;
            mainPixels = new uint[mainWidth * height];
            for (var y = 0; y < height; y++)
            {
                for (var px = 0; px < width; px++)
                {
                    var index = colorToIndex[pixels[y * width + px]];
                    var packedX = px / bundle;
                    var shift = (px % bundle) * bitsPerIndex;
                    mainPixels[y * mainWidth + packedX] |= (uint)(index << (8 + shift));
                }
            }

            // 调色板子图按增量存储（解码侧做前缀和）
            paletteDeltas = new List<uint>(tableSize);
            var previous = 0u;
            foreach (var color in palette)
            {
                paletteDeltas.Add(SubtractPixels(color, previous));
                previous = color;
            }
        }
        else
        {
            // >256 色：应用空间预测变换（残差 = 原图 − 预测，逐 16×16 块按搜索形态选模式）
            uint[]? residualBuffer = null;
            if (scratch is not null)
            {
                // 残差缓冲的长度参与输出语义（mainPixels.Length 驱动 LZ77 扫描范围），
                // 不是纯容量缓冲：只有长度精确相等才能复用。判定基准是当前图像素数
                // width*height——scratch.Pixels 本身按「≥」复用（其长度可能是旧图尺寸），
                // 用 pixels.Length 作基准会把旧图残留当当前图数据扫入指令流，小图产物
                // 暴涨越过 BitWriter 缓冲（锁定测试 RoundTrip_SmallAfterLarge_ScratchResidualNotReusedAcrossSizes）。
                var pixelCount = width * height;
                residualBuffer = scratch.Residual is { } cachedResidual && cachedResidual.Length == pixelCount
                    ? cachedResidual
                    : scratch.Residual = new uint[pixelCount];
            }
            mainPixels = BuildPredictorResidual(pixels, width, height, predictorBits, useMatch, step, perBlockHint, out predictorModes, residualBuffer, scratch?.PredictorModes);
            if (ProfilePhase) { LastPhaseSplit.SelectMs += PhaseTick(phaseStamp); phaseStamp = System.Diagnostics.Stopwatch.GetTimestamp(); }
            mainWidth = width;
            usedPredictor = true;
            if (scratch is not null)
            {
                selectedModes = scratch.SelectedModes is { } cachedModes && cachedModes.Length >= predictorModes.Count
                    ? cachedModes
                    : scratch.SelectedModes = new int[predictorModes.Count];
            }
            else
            {
                selectedModes = new int[predictorModes.Count];
            }

            for (var i = 0; i < predictorModes.Count; i++)
            {
                var mode = (int)(predictorModes[i] >> 8) & 0xFF;
                selectedModes[i] = mode;
                if (LastPredictorModeGrid is not null && i < LastPredictorModeGrid.Length) LastPredictorModeGrid[i] = mode;
            }
        }

        // 距离 1 的行程匹配：先扫一遍产出「字面量/回溯」指令流，再按指令流建频次
        AllocMark("main-pixels", ref allocStart);
        LastMainPixels = mainPixels;
        LastMainWidth = mainWidth;
        List<int> instructions;
        if (scratch is null) instructions = new List<int>();
        else instructions = scratch.Instructions ??= new List<int>();
        instructions.Clear(); // 每条 4 项（类型 4 占 8 项）：0=字面量、1=回溯距离 1、2=回溯距离 width、4=回溯任意距离
        var position = 0;
        int[] hashHead = scratch is null
            ? new int[1 << 18] // 4 像素前缀 → 链头（LZ4 风格），深度由 hashChainDepth 控制
            : scratch.HashHead ??= new int[1 << 18];
        int[] hashPrev;
        if (scratch is null)
        {
            hashPrev = new int[mainPixels.Length];
        }
        else if (scratch.HashPrev is { } cachedPrev && cachedPrev.Length >= mainPixels.Length)
        {
            hashPrev = cachedPrev;
        }
        else
        {
            // 尺寸变大：替换并回写缓存（旧实现只 new 不回写，尺寸一变就反复分配）
            hashPrev = new int[mainPixels.Length];
            scratch.HashPrev = hashPrev;
        }
        Array.Fill(hashHead, -1);
        Array.Fill(hashPrev, -1);
        var specialDistances = Vp8lDistance.BuildLookup(mainWidth); // 坐标码倒排表（解码端按同一宽度映射）
        AllocMark("hash-init", ref allocStart);
        while (position < mainPixels.Length)
        {
            var current = mainPixels[position];
            var run = 1;
            while (position + run < mainPixels.Length && mainPixels[position + run] == current && run < 4096) run++;

            // 上一行同列的回溯（distance = mainWidth，距离码 1 = DistanceMap[0] 的 (0,1)）：
            // 渐变与 UI 类语料跨行高度相似，这一路匹配比距离 1 的行程更省。
            // 注意行宽必须用打包域的 mainWidth（palette 路径下小于原始 width）
            var widthMatch = 0;
            if (position >= mainWidth && mainPixels[position - mainWidth] == current)
            {
                widthMatch = 1;
                while (position + widthMatch < mainPixels.Length && widthMatch < 4096 &&
                       mainPixels[position + widthMatch - mainWidth] == mainPixels[position + widthMatch])
                {
                    widthMatch++;
                }
            }

            // 哈希链近距匹配：同前缀位置串成链，沿链最多比较 hashChainDepth 个候选取最长，距离走线性码（d+120）
            var hashMatch = 0;
            var hashDistance = 0;
            if (position + 3 < mainPixels.Length)
            {
                var hash = Hash4(mainPixels[position], mainPixels[position + 1], mainPixels[position + 2], mainPixels[position + 3]);
                var candidate = hashHead[hash];
                hashHead[hash] = position;
                hashPrev[position] = candidate;
                var chain = 0;
                var limit = Math.Min(4096, mainPixels.Length - position);
                while (candidate >= 0 && candidate < position && chain < hashChainDepth)
                {
                    // VP8L 距离码值域上限 1,048,576（码 39 顶格 + 18 位额外位），线性码可表示距离 ≤ 1,048,456；
                    // 超远候选的额外位会被截断（解码端读出错误距离 → 拷贝源错位），跳过并沿链找更近的
                    if (position - candidate <= 1_048_456)
                    {
                        var length = 0;
                        while (length < limit && mainPixels[candidate + length] == mainPixels[position + length]) length++;
                        if (length > hashMatch)
                        {
                            hashMatch = length;
                            hashDistance = position - candidate;
                        }
                    }

                    candidate = hashPrev[candidate];
                    chain++;
                }
            }

            // 通用距离多付出约 10 位额外位，长度需比 width 匹配长 4 以上才划算
            if (hashMatch >= 3 && hashMatch >= widthMatch + 4)
            {
                AppendMatchDistance(instructions, hashMatch, hashDistance, specialDistances);
                InstructionTrace?.Add((4, position, hashMatch, hashDistance));
                position += hashMatch;
                continue;
            }

            if (widthMatch >= 3 && widthMatch >= run)
            {
                AppendMatch(instructions, widthMatch, previousRow: true);
                InstructionTrace?.Add((2, position, widthMatch, mainWidth));
                position += widthMatch;
                continue;
            }

            // 距离 1 的回溯复制的是「前一像素」：只有前一像素等于 current 时才能直接回溯，
            // 否则必须先把首像素写成字面量，再对剩余重复像素回溯（复制刚写出的字面量）。
            if (run >= 2 && position > 0 && mainPixels[position - 1] == current)
            {
                AppendMatch(instructions, run, previousRow: false);
                InstructionTrace?.Add((1, position, run, 1));
                position += run;
                continue;
            }

            instructions.Add(0);
            instructions.Add((int)current);
            instructions.Add(0);
            instructions.Add(0);
            LiteralTrace?.Add((position, current));
            InstructionTrace?.Add((0, position, 1, 0));
            position++;

            var remaining = run - 1;
            while (remaining >= 2)
            {
                var chunk = Math.Min(remaining, 4096);
                AppendMatch(instructions, chunk, previousRow: false);
                InstructionTrace?.Add((1, position, chunk, 1));
                position += chunk;
                remaining -= chunk;
            }

            if (remaining == 1)
            {
                instructions.Add(0);
                instructions.Add((int)current);
                instructions.Add(0);
                instructions.Add(0);
                LiteralTrace?.Add((position, current));
                InstructionTrace?.Add((0, position, 1, 0));
                position++;
            }
        }

        // 指令构成统计（诊断用，见 --kernel webp-stat）
        if (!FusedScan)
        {
            AllocMark("instr-scan", ref allocStart);
            var l = 0; var rn = 0; var w = 0; var h = 0;
            for (var si = 0; si < instructions.Count; si += instructions[si] == 4 ? 8 : 4)
            {
                switch (instructions[si]) { case 0: l++; break; case 1: rn++; break; case 2: w++; break; default: h++; break; }
            }

            LastStats = (l, rn, w, h);
        }

        // 五个字母表的频次与指令构成统计合并为一次遍历（原为两遍：instr-scan 与 freqs 分离，
        // 同一份 instructions 走两遍；106 万条指令的遍历不是小账）
        // G（含长度码）、R、B、A、距离
        if (ProfilePhase) { LastPhaseSplit.MatchMs += PhaseTick(phaseStamp); phaseStamp = System.Diagnostics.Stopwatch.GetTimestamp(); LastInstructionCount = (instructions.Count, mainPixels.Length); }
        var greenFreq = new int[256 + 24];
        var redFreq = new int[256];
        var blueFreq = new int[256];
        var alphaFreq = new int[256];
        var distanceFreq = new int[40];
        var literalCount = 0;
        var runCount = 0;
        var widthCount = 0;
        var hashCount = 0;
        for (var i = 0; i < instructions.Count; i += instructions[i] == 4 ? 8 : 4)
        {
            switch (instructions[i])
            {
                case 0:
                {
                    if (FusedScan) literalCount++;
                    var pixel = (uint)instructions[i + 1];
                    greenFreq[(int)((pixel >> 8) & 0xFF)]++;
                    redFreq[(int)((pixel >> 16) & 0xFF)]++;
                    blueFreq[(int)(pixel & 0xFF)]++;
                    alphaFreq[(int)(pixel >> 24)]++;
                    break;
                }
                case 1:
                {
                    if (FusedScan) runCount++;
                    greenFreq[256 + instructions[i + 1]]++;
                    distanceFreq[13]++; // 距离码 121（prefix 13，5 额外位，extra=24）
                    break;
                }
                case 2:
                {
                    if (FusedScan) widthCount++;
                    greenFreq[256 + instructions[i + 1]]++;
                    distanceFreq[0]++; // 距离码 1（prefix 0，无额外位）→ DistanceMap[0] 的 (0,1) → distance = width
                    break;
                }
                default:
                {
                    if (FusedScan) hashCount++;
                    greenFreq[256 + instructions[i + 1]]++;
                    distanceFreq[instructions[i + 4]]++; // 线性距离码 d+120 的 prefix 码
                    break;
                }
            }
        }

        if (FusedScan) LastStats = (literalCount, runCount, widthCount, hashCount);

        AllocMark("freqs", ref allocStart);
        var greenCode = CodeTable.Build(greenFreq, 15, scratch?.Huffman);
        var redCode = CodeTable.Build(redFreq, 15, scratch?.Huffman);
        var blueFreq2 = blueFreq;
        var blueCode = CodeTable.Build(blueFreq2, 15, scratch?.Huffman);
        var alphaCode = CodeTable.Build(alphaFreq, 15, scratch?.Huffman);
        var distanceCode = CodeTable.Build(distanceFreq, 15, scratch?.Huffman);
        AllocMark("code-tables", ref allocStart);

        var writer = new BitWriter(BufferPool.Rent(width * height * 6 + 1024));
        AllocMark("writer", ref allocStart);
        try
        {
            writer.WriteBits(0x2F, 8);
            writer.WriteBits(width - 1, 14);
            writer.WriteBits(height - 1, 14);
            writer.WriteBits(alphaUsed ? 1 : 0, 1);
            writer.WriteBits(0, 3);

            if (predictorModes is not null)
            {
                // 空间预测变换：类型 0（2 位）、块大小 log2 减 2（3 位）、模式子图（无头部完整图像流）
                writer.WriteBits(1, 1);
                writer.WriteBits(0, 2);
                writer.WriteBits(predictorBits - 2, 3);
                WriteSubImage(writer, predictorModes, scratch?.Huffman);
                writer.WriteBits(0, 1); // 变换列表终止位
            }
            else if (paletteDeltas is not null)
            {
                // 颜色索引变换：类型 3（2 位）、表长（8 位）、调色板子图（无头部的完整图像流）
                writer.WriteBits(1, 1);
                writer.WriteBits(3, 2);
                writer.WriteBits(paletteDeltas.Count - 1, 8);
                WriteSubImage(writer, paletteDeltas, scratch?.Huffman);
                writer.WriteBits(0, 1); // 变换列表终止位（解码器的变换循环在此退出）
            }
            else
            {
                writer.WriteBits(0, 1); // 无变换
            }

            AllocMark("subimage", ref allocStart);
            writer.WriteBits(0, 1); // 无颜色缓存
            writer.WriteBits(0, 1); // 单前缀组

            WriteCode(writer, greenCode, 256 + 24, scratch?.Huffman);
            WriteCode(writer, redCode, 256, scratch?.Huffman);
            WriteCode(writer, blueCode, 256, scratch?.Huffman);
            WriteCode(writer, alphaCode, 256, scratch?.Huffman);
            WriteCode(writer, distanceCode, 40, scratch?.Huffman);
            AllocMark("codewrite", ref allocStart);

            for (var i = 0; i < instructions.Count; i += instructions[i] == 4 ? 8 : 4)
            {
                if (instructions[i] == 0)
                {
                    var pixel = (uint)instructions[i + 1];
                    greenCode.Write(writer, (int)((pixel >> 8) & 0xFF));
                    redCode.Write(writer, (int)((pixel >> 16) & 0xFF));
                    blueCode.Write(writer, (int)(pixel & 0xFF));
                    alphaCode.Write(writer, (int)(pixel >> 24));
                }
                else if (instructions[i] == 4)
                {
                    greenCode.Write(writer, 256 + instructions[i + 1]);
                    if (instructions[i + 2] > 0) writer.WriteBits(instructions[i + 3], instructions[i + 2]);
                    distanceCode.Write(writer, instructions[i + 4]);
                    if (instructions[i + 5] > 0) writer.WriteBits(instructions[i + 6], instructions[i + 5]);
                }
                else if (instructions[i] == 2)
                {
                    greenCode.Write(writer, 256 + instructions[i + 1]);
                    if (instructions[i + 2] > 0) writer.WriteBits(instructions[i + 3], instructions[i + 2]);
                    distanceCode.Write(writer, 0); // 距离码 1 → 上一行同列，无额外位
                }
                else
                {
                    greenCode.Write(writer, 256 + instructions[i + 1]);
                    if (instructions[i + 2] > 0) writer.WriteBits(instructions[i + 3], instructions[i + 2]);
                    distanceCode.Write(writer, 13); // 距离码 121 → 扫描序距离 1
                    writer.WriteBits(24, 5);        // 121 = 96 + 24 + 1
                }
            }

            writer.Flush();
            if (ProfilePhase) LastPhaseSplit.BitMs += PhaseTick(phaseStamp);
            AllocMark("flush", ref allocStart);
            var length = writer.Length;
            if (destination.Length < length)
            {
                bytesWritten = length;
                error = EncodeError.BufferTooSmall;
                return false;
            }

            writer.Buffer.AsSpan(0, length).CopyTo(destination);
            bytesWritten = length;
            return true;
        }
        finally
        {
            BufferPool.Return(writer.Buffer);
        }
    }

    /// <summary>4 像素前缀哈希（18 位）。</summary>
    private static int Hash4(uint a, uint b, uint c, uint d) =>
        (int)(((a * 0x9E3779B1u) ^ (b * 0x85EBCA6Bu) ^ (c * 0xC2B2AE35u) ^ (d * 0x27D4EB2Fu)) >> 14) & ((1 << 18) - 1);

    /// <summary>长度或距离 → (prefix code, 额外位数, 额外位值)。VP8L 规范 5.2.2 前缀公式。
    /// 长度用 maxCode 24，距离用 40。</summary>
    private static (int Code, int ExtraBits, int ExtraValue) PrefixValue(int value, int maxCode)
    {
        if (value <= 4) return (value - 1, 0, 0);

        // 从 code=4 起找覆盖该值的区间：offset = (2+(c&1))<<((c-2)>>1)，区间宽 1<<extraBits
        for (var code = 4; code < maxCode; code++)
        {
            var extraBits = (code - 2) >> 1;
            var offset = (2 + (code & 1)) << extraBits;
            var range = 1 << extraBits;
            if (value <= offset + range) return (code, extraBits, value - offset - 1);
        }

        var lastCode = maxCode - 1;
        var lastBits = (lastCode - 2) >> 1;
        return (lastCode, lastBits, value - ((2 + (lastCode & 1)) << lastBits) - 1);
    }

    /// <summary>写出无头部子图（调色板）：无缓存、单前缀组、五张码表 + 逐像素字面量。</summary>
    private static void WriteSubImage(BitWriter writer, List<uint> paletteDeltas, HuffmanScratch? scratch)
    {
        var tableSize = paletteDeltas.Count;
        var greenFreq = new int[256 + 24];
        var redFreq = new int[256];
        var blueFreq = new int[256];
        var alphaFreq = new int[256];
        foreach (var delta in paletteDeltas)
        {
            greenFreq[(int)((delta >> 8) & 0xFF)]++;
            redFreq[(int)((delta >> 16) & 0xFF)]++;
            blueFreq[(int)(delta & 0xFF)]++;
            alphaFreq[(int)(delta >> 24)]++;
        }
        _ = paletteDeltas;

        var greenCode = CodeTable.Build(greenFreq, 15, scratch);
        var redCode = CodeTable.Build(redFreq, 15, scratch);
        var blueCode = CodeTable.Build(blueFreq, 15, scratch);
        var alphaCode = CodeTable.Build(alphaFreq, 15, scratch);
        var distanceCode = CodeTable.BuildEmpty(40);

        writer.WriteBits(0, 1); // 无颜色缓存；子图（allowMeta=false）直接读五张码表，不写单组位

        WriteCode(writer, greenCode, 256 + 24, scratch);
        WriteCode(writer, redCode, 256, scratch);
        WriteCode(writer, blueCode, 256, scratch);
        WriteCode(writer, alphaCode, 256, scratch);
        WriteCode(writer, distanceCode, 40, scratch);

        foreach (var delta in paletteDeltas)
        {
            greenCode.Write(writer, (int)((delta >> 8) & 0xFF));
            redCode.Write(writer, (int)((delta >> 16) & 0xFF));
            blueCode.Write(writer, (int)(delta & 0xFF));
            alphaCode.Write(writer, (int)(delta >> 24));
        }
    }

    /// <summary>逐块选预测模式并产出残差图。成本按圆周绝对差（残差模 256），每块抽样 1/4 像素试候选模式。
    /// 模式存绿色通道（解码端取 (mode >> 8) &amp; 0xFF）与规范一致。</summary>
    private static uint[] BuildPredictorResidual(uint[] pixels, int width, int height, int bits, bool useMatch, int step, int[]? perBlockHint, out List<uint> modes, uint[]? residualBuffer = null, List<uint>? modesBuffer = null)
    {
        var blockSize = 1 << bits;
        var blocksWide = (width + blockSize - 1) >> bits;
        var blocksHigh = (height + blockSize - 1) >> bits;
        modes = modesBuffer ?? new List<uint>(blocksWide * blocksHigh);
        modes.Clear();
        // 缓冲长度按当前图像素数定：pixels 可能是跨调用复用的更长数组，其 Length 不是当前图尺寸。
        // 每个块的 apply 段都逐像素写满，不存在未覆盖槽位，因此复用缓冲不会读到上一遍的残差。
        var residual = residualBuffer ?? new uint[width * height];
        Span<int> candidates = [1, 2, 7, 11]; // 默认四模式
        Span<uint> previous = stackalloc uint[blockSize]; // 块宽上限 16，循环外分配（CA2014）
        // 残差缓存：只有全像素遍（step=1，稠密遍）能缓存——抽样遍（step=2）只算偶数行，
        // 写残差会漏奇数行。L 恒为首位候选（candidates[0]=1），其 delta 在第一遍已经算过，
        // 直接写进残差缓冲；L 获胜时跳过第二遍整块重算。
        // 依据：--kernel webp-stat 实测获胜模式 L 占 82.0%（UiLow）/ 89.5%（PhotoLike），
        // 且第二遍残差（46.8 / 39.4 ms 插桩态）比模式选择段（22.2 ms）大 1.8-2.1 倍。
        var cacheResidual = CacheResidual && step == 1;

        var selectWatch = System.Diagnostics.Stopwatch.StartNew();
        for (var by = 0; by < blocksHigh; by++)
        {
            var y0 = by * blockSize;
            var y1 = Math.Min(height, y0 + blockSize);
            for (var bx = 0; bx < blocksWide; bx++)
            {
                var x0 = bx * blockSize;
                var x1 = Math.Min(width, x0 + blockSize);
                var bestMode = 1;
                var bestCost = long.MaxValue;
                var bestUnmatchable = int.MaxValue;
                var candidateCount = 4;
                if (perBlockHint is not null)
                {
                    // 逐块提示（双形态第二遍）：候选收窄为 [L, 稀疏遍该块赢家]——L 恒在首位作
                    // 剪枝锚，对手只有稀疏赢家一个，成本约为全候选的一半以下；稀疏赢家恰为 L
                    // 时退化为单模式，与抽样版成本相当
                    var winner = perBlockHint[by * blocksWide + bx];
                    candidates[0] = 1;
                    candidateCount = 1;
                    if (winner != 1) candidates[candidateCount++] = winner;
                }

                // 全像素试候选（不做跳行抽样）：匹配判据必须看到每一行——T 类预测的失败行
                // 紧贴随机行的下一行，与随机行奇偶相差 1，按固定步长跳行会系统性漏看
                // （UiLow 抽样步长 2 全部落在偶数行，T 失败行全在奇数行，非零计数失明）。
                // 字典序比较：不可匹配非零数优先。体积由指令流构成决定，残差只有走不进
                // 三条匹配路径（距离 1 行程 = 与左残差相同、宽度匹配 = 与上行同列残差相同、
                // 哈希链 = 行前缀重复，前两条可精确判）且非零时才成为字面量：
                // UiLow 撕裂残差与左与上都不同（计入，L 胜）；PhotoLike 的 Avg 行内常数残差
                // 与左相同（不计，7 胜）；L 的周期噪声注入点与左与上都不同（计入）。
                for (var ci = 0; ci < candidateCount; ci++)
                {
                    var mode = candidates[ci];
                    var unmatchable = 0;
                    var cost = 0L;
                    var pruned = false;
                    // L 遍（首位候选）顺带把 delta 写进残差缓冲：L 的预测就是左邻像素，
                    // 与第二遍 PredictAt(mode=1) 的边界规则一致（原点 0xFF000000、顶行左邻、
                    // 左列上邻），逐字节等价由 A/B 对拍与体积测试锁定。
                    var writeResidual = cacheResidual && mode == 1;
                    previous.Fill(0xFFFF_FFFFu); // 块首行哨兵：无上一行参照
                    // 专用邻居路径：四个候选只需 1~3 个邻居，通用 PredictAt 每像素固定取 4 个
                    // 并做三次边界判断。边界覆盖规则与其一致（原点哨兵、顶行强制 L、左列强制 T）。
                    for (var y = y0; y < y1 && !pruned; y += step)
                    {
                        var rowBase = y * width;
                        var topRowBase = rowBase - width;
                        var leftPixel = x0 > 0 ? pixels[rowBase + x0 - 1] : 0xFF000000u;
                        var leftDelta = 0xFFFF_FFFFu;
                        var col = 0;
                        for (var x = x0; x < x1; x += step, col += step)
                        {
                            var pixel = pixels[rowBase + x];
                            uint predicted;
                            if (y == 0)
                            {
                                predicted = x == 0 ? 0xFF000000u : leftPixel;
                            }
                            else if (x == 0)
                            {
                                predicted = pixels[topRowBase];
                            }
                            else if (mode == 1)
                            {
                                predicted = leftPixel;
                            }
                            else if (mode == 2)
                            {
                                predicted = pixels[topRowBase + x];
                            }
                            else if (mode == 7)
                            {
                                predicted = Vp8lPredict.Average2(leftPixel, pixels[topRowBase + x]);
                            }
                            else if (mode == 11)
                            {
                                predicted = Vp8lPredict.Select(leftPixel, pixels[topRowBase + x], pixels[topRowBase + x - 1]);
                            }
                            else
                            {
                                predicted = Vp8lPredict.PredictAt(pixels, width, height, x, y, mode);
                            }

                            var delta = Vp8lPredict.Subtract(pixel, predicted);
                            if (writeResidual) residual[y * width + x] = delta;
                            if (delta != 0 && delta != leftDelta && delta != previous[col]) unmatchable++;
                            leftDelta = delta;
                            previous[col] = delta;
                            if (CostSimd)
                            {
                                // 4 通道 abs 和走 PABSB + PSADBW：低 4 lane 是 delta 的 4 个通道
                                // （CreateScalar 只置 lane 0，其余为 0），SAD 对零求绝对差即绝对值和。
                                var abs = Ssse3.Abs(Vector128.CreateScalar(delta).AsSByte());
                                cost += Sse2.SumAbsoluteDifferences(abs, Vector128<byte>.Zero).GetElement(0);
                            }
                            else
                            {
                                cost += WrappedDelta((int)(delta >> 24)) + WrappedDelta((int)((delta >> 16) & 0xFF)) +
                                        WrappedDelta((int)((delta >> 8) & 0xFF)) + WrappedDelta((int)(delta & 0xFF));
                            }

                            leftPixel = pixel;
                        }

                        // 剪枝：unmatchable 已超当前最优则该模式必败（幅度次级判据只在同 unmatchable 时生效）
                        if (useMatch && unmatchable > bestUnmatchable) pruned = true;
                    }

                    if (pruned) continue;

                    var better = useMatch
                        ? unmatchable < bestUnmatchable || (unmatchable == bestUnmatchable && cost < bestCost)
                        : cost < bestCost;
                    if (better)
                    {
                        bestUnmatchable = unmatchable;
                        bestCost = cost;
                        bestMode = mode;
                    }
                }

                modes.Add(0xFF000000u | ((uint)bestMode << 8));
                if (cacheResidual && bestMode == 1)
                {
                    // L 获胜：残差已由第一遍写好（L 遍内联路径与 PredictAt(mode=1) 逐字节等价）
                    if (ProfileResidual) BestModeHist[bestMode]++;
                    continue;
                }

                System.Diagnostics.Stopwatch? residualWatch = ProfileResidual ? System.Diagnostics.Stopwatch.StartNew() : null;
                for (var y = y0; y < y1; y++)
                {
                    for (var x = x0; x < x1; x++)
                    {
                        var predicted = Vp8lPredict.PredictAt(pixels, width, height, x, y, bestMode);
                        residual[y * width + x] = Vp8lPredict.Subtract(pixels[y * width + x], predicted);
                    }
                }

                if (residualWatch is not null) LastResidualMs += residualWatch.Elapsed.TotalMilliseconds;
            }
        }

        LastSelectMs = selectWatch.Elapsed.TotalMilliseconds;

        return residual;
    }

    private static int WrappedDelta(int value)
    {
        var v = value & 0xFF;
        return v < 128 ? v : 256 - v;
    }

    /// <summary>追加回溯指令。previousRow 为真时走距离 width（距离码 1），否则走距离 1（距离码 121）。</summary>
    private static void AppendMatch(List<int> instructions, int length, bool previousRow)
    {
        var (lengthCode, lengthExtraBits, lengthExtraValue) = PrefixValue(length, 24);
        instructions.Add(previousRow ? 2 : 1);
        instructions.Add(lengthCode);
        instructions.Add(lengthExtraBits);
        instructions.Add(lengthExtraValue);
    }

    /// <summary>追加任意距离的回溯指令（类型 4，占 8 项）：近距优先用坐标短码，其余线性码 d+120。</summary>
    private static void AppendMatchDistance(List<int> instructions, int length, int distance, Dictionary<int, int> specialDistances)
    {
        var (lengthCode, lengthExtraBits, lengthExtraValue) = PrefixValue(length, 24);
        var distanceValue = specialDistances.TryGetValue(distance, out var shortCode) ? shortCode : distance + 120;
        var (distanceCode, distanceBits, distanceValue2) = PrefixValue(distanceValue, 40);
        instructions.Add(4);
        instructions.Add(lengthCode);
        instructions.Add(lengthExtraBits);
        instructions.Add(lengthExtraValue);
        instructions.Add(distanceCode);
        instructions.Add(distanceBits);
        instructions.Add(distanceValue2);
        instructions.Add(0);
    }

    /// <summary>逐通道模减（解码侧 AddPixels 的逆）：d = a - b（每字节模 256）。</summary>
    private static uint SubtractPixels(uint a, uint b)
    {
        var da = (int)((a >> 24) & 0xFF) - (int)((b >> 24) & 0xFF);
        var dr = (int)((a >> 16) & 0xFF) - (int)((b >> 16) & 0xFF);
        var dg = (int)((a >> 8) & 0xFF) - (int)((b >> 8) & 0xFF);
        var db = (int)(a & 0xFF) - (int)(b & 0xFF);
        return (uint)(((da & 0xFF) << 24) | ((dr & 0xFF) << 16) | ((dg & 0xFF) << 8) | (db & 0xFF));
    }

    private static void WriteCode(BitWriter writer, CodeTable table, int alphabetSize, HuffmanScratch? scratch)
    {
        var lengths = table.Lengths;
        var nonzero = 0;
        var first = -1;
        var second = -1;
        for (var i = 0; i < alphabetSize; i++)
        {
            if (lengths[i] == 0) continue;
            nonzero++;
            if (first < 0) first = i;
            else if (second < 0) second = i;
        }

        // 简单码只支持 0..255 的符号（symbol1 固定 8 位）；超出则走正常码长编码
        var allSmall = first >= 0 && first <= 255 && (second < 0 || second <= 255);
        if (nonzero <= 2 && allSmall)
        {
            // 简单码
            writer.WriteBits(1, 1);
            writer.WriteBits(nonzero <= 1 ? 0 : 1, 1);
            var symbol = Math.Max(0, first);
            var use8 = symbol > 1 ? 1 : 0;
            writer.WriteBits(use8, 1);
            writer.WriteBits(symbol, 1 + 7 * use8);
            if (nonzero == 2)
            {
                writer.WriteBits(second < 0 ? 0 : second, 8);
            }

            return;
        }

        // 普通码：先对码长序列做游程编码
        writer.WriteBits(0, 1);
        var rle = RleCodeLengths(lengths, alphabetSize, scratch is null ? null : scratch.Rle ??= new List<(int, int, int)>());
        var clFreq = new int[19];
        foreach (var symbol in rle) clFreq[symbol.Symbol]++;
        // 码长表的码长字段只有 3 位（0..7），构建时限深 7，超出时平滑频次重试
        var clTable = CodeTable.Build(clFreq, maxCodeLength: 7, scratch);

        writer.WriteBits(19 - 4, 4);
        ReadOnlySpan<int> order = [17, 18, 0, 1, 2, 3, 4, 5, 16, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15];
        for (var i = 0; i < 19; i++) writer.WriteBits(clTable.Lengths[order[i]], 3);

        writer.WriteBits(0, 1); // max_symbol = 字母表大小

        foreach (var (symbol, extraBits, extraValue) in rle)
        {
            clTable.Write(writer, symbol);
            if (extraBits > 0) writer.WriteBits(extraValue, extraBits);
        }
    }

    private static List<(int Symbol, int ExtraBits, int ExtraValue)> RleCodeLengths(byte[] lengths, int alphabetSize, List<(int, int, int)>? buffer = null)
    {
        var result = buffer ?? new List<(int, int, int)>();
        result.Clear();
        var index = 0;
        var previousNonZero = 8;
        while (index < alphabetSize)
        {
            var value = lengths[index];
            var run = 1;
            while (index + run < alphabetSize && lengths[index + run] == value) run++;

            if (value == 0)
            {
                var remaining = run;
                while (remaining >= 11)
                {
                    var count = Math.Min(138, remaining);
                    result.Add((18, 7, count - 11));
                    remaining -= count;
                }

                while (remaining >= 3)
                {
                    var count = Math.Min(10, remaining);
                    result.Add((17, 3, count - 3));
                    remaining -= count;
                }

                for (var i = 0; i < remaining; i++) result.Add((0, 0, 0));
            }
            else
            {
                // 首个非零值直接发出，后续相同值用 16 号重复
                result.Add((value, 0, 0));
                previousNonZero = value;
                var remaining = run - 1;
                while (remaining >= 3)
                {
                    var count = Math.Min(6, remaining);
                    result.Add((16, 2, count - 3));
                    remaining -= count;
                }

                for (var i = 0; i < remaining; i++) result.Add((previousNonZero, 0, 0));
            }

            index += run;
        }

        return result;
    }

    internal sealed class CodeTable
    {
        private readonly int[] _codes;
        private readonly byte[] _lengths;
        private readonly int _alphabetSize;
        private readonly bool _single;

        private CodeTable(int[] codes, byte[] lengths, int alphabetSize, int singleSymbol = -1)
        {
            _codes = codes;
            _lengths = lengths;
            _alphabetSize = alphabetSize;
            _single = singleSymbol >= 0;
        }

        public byte[] Lengths => _lengths;

        public static CodeTable BuildEmpty(int alphabetSize) => new(new int[alphabetSize], new byte[alphabetSize], alphabetSize);

        public static CodeTable Build(int[] frequencies, int maxCodeLength = 15, HuffmanScratch? scratch = null)
        {
            var alphabetSize = frequencies.Length;
            // lengths 进入返回实例并在写出阶段使用，不能复用；临时容器走 scratch
            var lengths = new byte[alphabetSize];
            var symbols = scratch is null ? new List<int>() : scratch.Symbols ??= new List<int>();
            symbols.Clear();
            for (var i = 0; i < alphabetSize; i++)
            {
                if (frequencies[i] > 0) symbols.Add(i);
            }

            if (symbols.Count == 0)
            {
                lengths[0] = 1;
                return new CodeTable([0], lengths, alphabetSize, singleSymbol: 0);
            }

            if (symbols.Count == 1)
            {
                lengths[symbols[0]] = 1;
                return new CodeTable([0], lengths, alphabetSize, singleSymbol: symbols[0]);
            }

            // 简单 Huffman：反复合并最小频次；超上限层数时对频次做平滑后重试
            while (true)
            {
                var built = BuildLengths(frequencies, symbols, maxCodeLength, lengths, scratch);
                if (built) break;
                for (var i = 0; i < alphabetSize; i++) if (frequencies[i] > 0) frequencies[i] = (frequencies[i] + 1) / 2;
            }

            // 规范码分配（RFC 1951 式）：按长度递增，同长度按符号升序。
            // 存位反序值：码字 MSB 先写入，反序后即为 LSB 位流一次写入的位序（Write 直接消费）
            var codes = new int[alphabetSize];
            // 手写排序替代 OrderBy/ThenBy/ToArray 的三次分配：键为 (码长, 符号)，符号唯一故无相等键
            int[] ordered;
            if (scratch is not null)
            {
                ordered = scratch.Ordered is { } cachedOrdered && cachedOrdered.Length >= symbols.Count
                    ? cachedOrdered
                    : scratch.Ordered = new int[symbols.Count];
            }
            else
            {
                ordered = new int[symbols.Count];
            }

            for (var i = 0; i < symbols.Count; i++) ordered[i] = symbols[i];
            Array.Sort(ordered, 0, symbols.Count, Comparer<int>.Create((a, b) =>
            {
                var byLength = lengths[a].CompareTo(lengths[b]);
                return byLength != 0 ? byLength : a.CompareTo(b);
            }));
            var code = 0;
            var index = 0;
            var previousLength = 0;
            // ordered 可能复用更大的缓冲：上界必须用有效符号数，不能用数组长度
            for (var length = 1; length <= 15 && index < symbols.Count; length++)
            {
                code <<= length - previousLength;
                previousLength = length;
                while (index < symbols.Count && lengths[ordered[index]] == length)
                {
                    var reversed = 0;
                    for (var i = 0; i < length; i++) reversed |= ((code >> (length - 1 - i)) & 1) << i;
                    codes[ordered[index]] = reversed;
                    code++;
                    index++;
                }
            }

            return new CodeTable(codes, lengths, alphabetSize);
        }

        private static bool BuildLengths(int[] frequencies, List<int> symbols, int maxCodeLength, byte[] lengths, HuffmanScratch? scratch)
        {
            Array.Clear(lengths, 0, lengths.Length);
            var nodes = scratch is null ? new List<(long Weight, int Left, int Right, int Symbol)>() : scratch.Nodes ??= new List<(long Weight, int Left, int Right, int Symbol)>();
            nodes.Clear();
            var queue = scratch is null ? new PriorityQueue<int, long>() : scratch.Queue ??= new PriorityQueue<int, long>();
            queue.Clear();

            foreach (var symbol in symbols)
            {
                nodes.Add((frequencies[symbol], -1, -1, symbol));
                queue.Enqueue(nodes.Count - 1, frequencies[symbol]);
            }

            while (queue.Count > 1)
            {
                var left = queue.Dequeue();
                var right = queue.Dequeue();
                var weight = nodes[left].Weight + nodes[right].Weight;
                nodes.Add((weight, left, right, -1));
                queue.Enqueue(nodes.Count - 1, weight);
            }

            var root = queue.Dequeue();
            var depths = scratch?.Depths is { } cachedDepths && cachedDepths.Length >= nodes.Count
                ? cachedDepths
                : (scratch is not null ? scratch.Depths = new int[nodes.Count] : new int[nodes.Count]);
            var stack = scratch is null ? new Stack<(int Node, int Depth)>() : scratch.Walk ??= new Stack<(int Node, int Depth)>();
            stack.Clear();
            stack.Push((root, 0));
            var maxDepth = 0;
            while (stack.Count > 0)
            {
                var (node, depth) = stack.Pop();
                depths[node] = depth;
                if (nodes[node].Symbol >= 0)
                {
                    if (depth == 0) depth = 1;
                    if (depth > maxDepth) maxDepth = depth;
                    lengths[nodes[node].Symbol] = (byte)depth;
                    continue;
                }

                stack.Push((nodes[node].Left, depth + 1));
                stack.Push((nodes[node].Right, depth + 1));
            }

            return maxDepth <= maxCodeLength;
        }

        public void Write(BitWriter writer, int symbol)
        {
            if (_single)
            {
                return; // 单叶子树不消费位
            }

            if (symbol < 0 || symbol >= _alphabetSize) return;
            var length = _lengths[symbol];
            if (length == 0) return;
            if (Log is not null && Log.Count < 12) Log.Add($"write sym={symbol} len={length} code={_codes[symbol]}");
            // 码字在 Build 时已存位反序值（MSB 先写的码字反序后恰为 LSB 位流的写入序），一次写入
            writer.WriteBits(_codes[symbol], length);
        }
    }

    /// <summary>
    /// 诊断开关：false 时 BitWriter 回到逐字节填位形态，仅供 <c>--kernel webp-cost-ab</c>
    /// 同进程交替对比。生产恒为 true。依据：位写入段占判定语料 49.5%
    /// （--kernel webp-stat 三段归因），逐字节形态每次 WriteBits 至少一次 Buffer
    /// 读-改-写；累加器形态每 32 位一次 4 字节落盘。
    /// </summary>
    /// <summary>
    /// 诊断开关：false 时指令构成统计与频次统计分成两遍遍历（合并前形态），仅供
    /// <c>--kernel webp-cost-ab</c> 同进程交替对比。生产恒为 true。
    /// </summary>
    internal static bool FusedScan = true;

    internal sealed class BitWriter
    {
        private ulong _accumulator;
        private int _bitCount;
        private int _bytePosition;

        public BitWriter(byte[] buffer)
        {
            Buffer = buffer;
        }

        public byte[] Buffer { get; }

        public int Length => _bytePosition + (_bitCount + 7) / 8;

    /// <summary>
    /// 诊断开关：false 时回到逐字节填位形态，仅供 <c>--kernel webp-cost-ab</c> 同进程交替对比。
    /// 生产恒为 true。依据：位写入段占判定语料 49.5%（--kernel webp-stat 三段归因），
    /// 逐字节形态每次 WriteBits 至少一次 Buffer 读-改-写；累加器形态每 32 位一次 4 字节落盘。
    /// </summary>
    internal static bool AccumulatorEnabled = true;

        public void WriteBits(int value, int count)
        {
            // count > 32 时累加器数学不成立（_bitCount < 32 + count 可能超 64），退回逐字节
            if (!AccumulatorEnabled || count > 32)
            {
                WriteBitsByteWise(value, count);
                return;
            }

            // 64 位累加器：码字/附加位一次拼入（count ≤ 32 且 _bitCount < 32，故不溢出），
            // 满 32 位一次落 4 字节（LSB 序，与逐字节形态逐位等价）。
            var mask = count >= 32 ? 0xFFFFFFFFu : (1u << count) - 1u;
            _accumulator |= (ulong)(value & mask) << _bitCount;
            _bitCount += count;
            while (_bitCount >= 32)
            {
                Buffer[_bytePosition] = (byte)_accumulator;
                Buffer[_bytePosition + 1] = (byte)(_accumulator >> 8);
                Buffer[_bytePosition + 2] = (byte)(_accumulator >> 16);
                Buffer[_bytePosition + 3] = (byte)(_accumulator >> 24);
                _accumulator >>= 32;
                _bitCount -= 32;
                _bytePosition += 4;
            }
        }

        /// <summary>原形态（对照用）：按目标字节剩余位宽逐字节填入，进入新字节先清零。</summary>
        private void WriteBitsByteWise(int value, int count)
        {
            var bitPosition = _bytePosition * 8 + _bitCount;
            while (count > 0)
            {
                var byteIndex = bitPosition >> 3;
                var bitIndex = bitPosition & 7;
                if (bitIndex == 0) Buffer[byteIndex] = 0;
                var take = Math.Min(count, 8 - bitIndex);
                Buffer[byteIndex] |= (byte)((value & ((1 << take) - 1)) << bitIndex);
                value >>>= take;
                bitPosition += take;
                count -= take;
            }

            _bytePosition = bitPosition >> 3;
            _bitCount = bitPosition & 7;
        }

        public void Flush()
        {
            // 逐字节形态已在 WriteBits 内把末尾部分字节填完（_accumulator 未使用），
            // 只有累加器形态需要把余位落成部分字节（池化缓冲不保证为 0，逐字节显式赋值）。
            if (!AccumulatorEnabled) return;
            while (_bitCount > 0)
            {
                var take = Math.Min(_bitCount, 8);
                Buffer[_bytePosition] = (byte)(_accumulator & ((1UL << take) - 1));
                _accumulator >>= take;
                _bitCount -= take;
                _bytePosition++;
            }
        }
    }
}
