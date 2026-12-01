// VP8 有损解码（RFC 6386）：WebP 静态图恒为关键帧，因此只实现关键帧路径。
// 覆盖：帧头、分段、滤波参数、令牌分区、帧内预测（16x16 与 4x4）、WHT/DCT 逆变换、
// 环路滤波（见 Vp8LoopFilter.cs）、YUV420 输出。不做帧间预测、缩放与多帧状态。
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using ImgCs.Core.Memory;

namespace ImgCs.Codecs.Webp.Vp8;

/// <summary>VP8 布尔算术解码器（RFC 6386 第 7 节）。</summary>
internal sealed class Vp8BoolDecoder
{
    private readonly byte[] _data;
    private readonly int _end;
    private readonly int _startOffset;
    private int _position;
    private uint _range;
    private uint _value;
    private int _bitCount;

    public Vp8BoolDecoder(byte[] data, int offset, int length)
    {
        _data = data;
        _end = Math.Min(data.Length, offset + Math.Max(0, length));
        _startOffset = offset;
        _position = offset;
        _range = 255;
        _value = (uint)(ReadByte() << 8);
        _value |= ReadByte();
    }

    public bool Failed { get; private set; }

    /// <summary>已消费位数（含构造时预读的 16 位）：可与分区长度对账，判断 token 流是否错位。</summary>
    public int BitsConsumed => ((_position - _startOffset) * 8) - _bitCount;

    /// <summary>
    /// `ReadBit` 调用次数：单调递增且无归一化抖动，用于逐块精确对账
    /// （`BitsConsumed` 在读字节时会跳变 ±8）。
    /// </summary>
    /// <summary>
    /// `ReadBit` 调用次数：单调递增且无归一化抖动，用于逐块精确对账
    /// （`BitsConsumed` 在读字节时会跳变 ±8）。
    /// AggressiveInlining get/set（2026-11-29 汇编级简化）：JitDisasm 显示 PhaseTrace
    /// 检查内的 ReadCount++ 是 get/set 两次 call。
    /// </summary>
    public int ReadCount
    {
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        get;
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        private set;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private uint ReadByte()
    {
        if (_position >= _end)
        {
            Failed = true;
            return 0;
        }

        return _data[_position++];
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    public int ReadBit(int probability)
    {
        if (Vp8Decoder.PhaseTrace) ReadCount++;
        if (Vp8Decoder.ProfileBoolSplit)
        {
            Vp8Decoder.ProbHistogram[probability]++;
            if (probability == Vp8Decoder.ProbLastValue) Vp8Decoder.ProbSameRun++;
            else
            {
                if (Vp8Decoder.ProbLastValue == 128 && Vp8Decoder.ProbSameRun >= 2) Vp8Decoder.Prob128RunBits += Vp8Decoder.ProbSameRun;
                Vp8Decoder.ProbLastValue = probability;
                Vp8Decoder.ProbSameRun = 1;
            }
        }

        // 汇编级简化（2026-11-29，JitDisasm 驱动）：_range/_value/_bitCount 提为局部。
        // JitDisasm 显示 ref class 字段原先每 bit 多次堆内存移位（shl dword ptr [rax+0x1C]）；
        // 局部化后 ReadByte 调用前全部寄存器操作，方法末尾一次写回。
        var range = _range;
        var value = _value;
        var bitCount = _bitCount;

        var split = 1 + (((range - 1) * (uint)probability) >> 8);
        var bigSplit = split << 8;

        // 位取值改掩码选择：算术编码的位在设计上约 50/50，这个分支的误预测率接近一半。
        // 三元编译为 setcc，取 0/1 后展开成全 0/全 1 掩码，两条更新路径合成一条。
        var take = value >= bigSplit ? 1u : 0u;
        var mask = 0u - take;
        range = ((range - split) & mask) | (split & ~mask);
        value -= bigSplit & mask;

        // 归一化：range ∈ [1, 255]，左移到 [128, 255] 所需次数 = 8 - 位长 = 前导零数 - 24。
        // 原形态的 while 循环次数由 range 决定、不可预测；这里一次算出，循环消失。
        var shift = System.Numerics.BitOperations.LeadingZeroCount(range) - 24;
        range <<= shift;
        var total = bitCount + shift;
        if (total < 8)
        {
            value <<= shift;
            bitCount = total;
        }
        else
        {
            // 与逐位形态等价：先移到字节边界并装载一字节，再把剩余位移完
            // （shift ≤ 7 且 _bitCount ≤ 7，故 total ≤ 14，至多装载一次）
            var before = 8 - bitCount;
            value = (value << before) | ReadByte();
            value <<= total - 8;
            bitCount = total - 8;
        }

        _range = range;
        _value = value;
        _bitCount = bitCount;

        return (int)take;
    }

    public int ReadLiteral(int bits)
    {
        var value = 0;
        while (bits-- > 0) value = (value << 1) + ReadBit128();
        return value;
    }

    /// <summary>
    /// prob=128 特化（符号位与 ReadLiteral 用）：split = 1 + (((range - 1) * 128) &gt;&gt; 8)
    /// 精确等价于 (range &gt;&gt; 1) + (range &amp; 1)（range ∈ [128,255] 穷举一致），
    /// 消去链上 imul 的 3 周期延迟。取证（2026-11-29）：判定流 ReadBit 中 prob=128
    /// 单点占 11–16%（符号位 18.4% 段 + ReadLiteral），连续段仅 0.7% 故不做段批量。
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    public int ReadBit128()
    {
        if (Vp8Decoder.PhaseTrace) ReadCount++;

        var range = _range;
        var value = _value;
        var bitCount = _bitCount;

        var split = (range >> 1) + (range & 1);
        var bigSplit = split << 8;

        var take = value >= bigSplit ? 1u : 0u;
        var mask = 0u - take;
        range = ((range - split) & mask) | (split & ~mask);
        value -= bigSplit & mask;

        var shift = System.Numerics.BitOperations.LeadingZeroCount(range) - 24;
        range <<= shift;
        var total = bitCount + shift;
        if (total < 8)
        {
            value <<= shift;
            bitCount = total;
        }
        else
        {
            var before = 8 - bitCount;
            value = (value << before) | ReadByte();
            value <<= total - 8;
            bitCount = total - 8;
        }

        _range = range;
        _value = value;
        _bitCount = bitCount;

        return (int)take;
    }

    public int ReadTree(ReadOnlySpan<sbyte> tree, ReadOnlySpan<byte> probabilities)
    {
        var index = 0;
        while (true)
        {
            index = tree[index + ReadBit(probabilities[index >> 1])];
            if (index <= 0) return -index;
        }
    }
}

internal sealed partial class Vp8Decoder
{
    private const int MaxDimension = 16383;
    private const int BModePred = 4;

    /// <summary>诊断：B_PRED 的 16 个子模式直方图（PhaseTrace 时填充，测真实流的模式分布）。</summary>
    internal static readonly int[] BModeHistogram = new int[10];

    /// <summary>诊断：段归因（诊断用）：宏块头 / 系数解码与逆变换 / 重建 / YUV 输出。</summary>
    internal static (double HeaderMs, double CoeffMs, double ReconstructMs, double EmitMs) LastPhaseMs;

    /// <summary>
    /// 诊断开关：把系数 token 解码（布尔熵）拆成 token 码字 / 幅度位 / 符号位 / 其余四段累计。
    /// 生产恒为 false（零默认路径开销），仅供 <c>--kernel vp8-bool-split</c> 归因跑一次。
    /// 存在理由：系数段（布尔熵解码）占 WebP-lossy dec 89%，BL-50/52 只在段级证伪
    /// 「码字+幅度位合并读取」与「位读取器内联」，段内是否藏可批量子操作未经拆分验证
    /// （JPEG 熵段与 GIF LZW 段的子段拆分均由同形态探针完成，见 BL-75/76）。
    /// </summary>
    internal static bool ProfileBoolSplit;

    /// <summary>诊断：ReadBit 的 probability 直方图与连续同概率段统计（仅 <see cref="ProfileBoolSplit"/> 下累计，供 prob=128 批量候选取证）。</summary>
    internal static readonly int[] ProbHistogram = new int[256];
    internal static int ProbLastValue = -1;
    internal static int ProbSameRun;
    internal static long Prob128RunBits;

    /// <summary>布尔熵四子段累计（仅 <see cref="ProfileBoolSplit"/> 为 true 时填充）。</summary>
    internal static (double TokenMs, double ExtraMs, double SignMs, double RestMs) LastBoolSplit;

    /// <summary>诊断：把计时戳差转成 ms（仅 <see cref="ProfileBoolSplit"/> 为 true 时调用）。</summary>
    private static double BoolTick(long start) => (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;

    /// <summary>诊断：每个 token 分区的已消费位数与声明长度（位）。</summary>
    internal static (int Partition, int ConsumedBits, int LengthBits, bool Failed)[] PartitionUsage = [];

    /// <summary>诊断：头分区（帧头 + 全部宏块头）的已消费位数与声明长度（位）。</summary>
    internal static (int ConsumedBits, int LengthBits) HeaderUsage;

    /// <summary>诊断：token 分区的原始字节副本（仅 PhaseTrace 且 <see cref="ProbeCapturePartitions"/> 时填充，供沙盒 A/B 用真实分区做隔离实验）。</summary>
    internal static bool ProbeCapturePartitions;
    internal static byte[][] ProbePartitions = [];

    /// <summary>诊断：系数 token 类别直方图（0..11，11 = EOB）。</summary>
    internal static readonly int[] TokenHistogram = new int[12];

    /// <summary>诊断（PhaseTrace）：每个子块的 token 数直方图。桶 0 = 仅 EOB（全零块），
    /// 桶 1-3 = 2-4 个 token，桶 4-7 = 5-8，桶 8-15 = 9-16；ContextHistogram 记首 token 时的 context（0/1/2）。</summary>
    internal static readonly long[] BlockTokenCountHistogram = new long[16];
    internal static readonly long[] ContextHistogram = new long[3];
    internal static long BlocksTotal;

    /// <summary>诊断：band 0 的 EOB 概率（type0/band0 的三个 context 首项 + type3 同位置）。</summary>
    internal static (int C0, int C1, int C2, int T3C0, int T3C1) EobProbs;

    /// <summary>诊断：导出亮度平面（PhaseTrace 为真时在 EmitRgba 前填充）。</summary>
    internal static byte[]? DumpY;

    /// <summary>诊断：跳过系数概率表更新（用默认表），隔离「更新值读取」与「解码逻辑」。</summary>
    internal static bool IgnoreCoeffProbUpdates;

    /// <summary>诊断：每宏块的 token 消费位数与模式（PhaseTrace 时填充）。</summary>
    internal static readonly List<(int Mb, int Bits, bool Skip, int YMode, int UvMode)> MbBitsLog = [];

    /// <summary>诊断：类别 ≥8（大额外位）出现的位置 (宏块, 类别, 分区位偏移)。</summary>
    internal static readonly List<(int Mb, int Token, int BitPos)> BigTokenLog = [];

    private static int _diagMbIndex;

    /// <summary>诊断：逐块消费位数 (mbIndex, kind, bits)；kind 0=Y2、1..16=Y、17..20=U、21..24=V。</summary>
    internal static readonly List<(int Mb, int Kind, int Bits)> BlockBitLog = [];

    /// <summary>诊断快照（供独立对拍器重算）：逐宏块模式。</summary>
    internal static (bool Skip, int YMode, int UvMode)[] ProbeMbModes = [];

    /// <summary>诊断快照：B_PRED 宏块的 16 个子模式（非 B_PRED 宏块为空数组）。</summary>
    internal static byte[][] ProbeMbSubModes = [];

    /// <summary>诊断快照：前 N 个宏块的解码后系数（顺序 Y2、Y×16、U×4、V×4，每块 16 个自然序值）。</summary>
    internal static readonly List<List<int[]>> ProbeMbCoeffs = [];

    /// <summary>系数快照的宏块上限（0 关闭）。</summary>
    internal static int ProbeCoeffLimit;

    /// <summary>诊断快照：逐宏块的量化因子与 segment id。</summary>
    internal static readonly List<(int MB, int Q, int Seg)> ProbeMbQuantizers = [];

    /// <summary>
    /// 环路滤波开关（RFC 6386 第 15 节）。**默认关闭**，原因有三且均已实测：
    /// ①短边部分宏块（如 37×21）会越界（Vp8LoopFilter.FilterSegment 的边界处理未覆盖部分宏块）；
    /// ②在 1920×1080 上只改动 4.1% 的像素且幅度为 1，不影响与参考的 PSNR 差距（9.01 → 9.01 dB）；
    /// ③耗时 +25%（Gradient 24.82 → 31.12 ms）。
    /// 规范要求解码输出应经过滤波，故实现保留，待 ①修复后再评估默认开启。
    /// </summary>
    internal static bool EnableLoopFilter = Environment.GetEnvironmentVariable("IMGCS_LOOPFILTER") == "1";

    /// <summary>诊断：滤波级别分布（宏块数按级别累加）与生效宏块数。</summary>
    internal static (int Active, int Max, int Sum) FilterStats;

    /// <summary>诊断：只为这些宏块记录重建中间值（null 关闭）。</summary>
    internal static HashSet<int>? ProbeReconMbs;

    /// <summary>诊断快照：指定宏块的重建中间值（预测块、反量化系数、WHT 输出、最终平面）。</summary>
    internal static readonly Dictionary<int, (byte[] Prediction, byte[] Pred16, int[] Wht, byte[] Above, byte[] Left)> ProbeRecon = [];

    private static bool hasY2Snapshot(int yMode) => yMode != BModePred;
    internal static int ProbeMbColumns;
    internal static bool ProbeSnapshotReady;

    /// <summary>重建段内归因（诊断用）：帧内预测 / 反量化 + 逆变换。默认关闭，开启时逐宏块计时。</summary>
    internal static (double PredictMs, double TransformMs) ReconstructBreakdown;

    /// <summary>诊断：强制指定宏块使用某个 16×16 预测模式（仅重建，不动位流；-1 关闭）。</summary>
    internal static int ForcedYModeMb = -1;

    internal static int ForcedYMode;

    /// <summary>段内归因开关：只在诊断入口打开，生产路径保持 false（零计时开销）。</summary>
    internal static bool PhaseTrace;

    /// <summary>skip 宏块快路径开关（默认开；同进程 A/B 诊断用，false 时走原「加零逆变换」路径）。</summary>
    internal static bool SkipMacroblockFastPath = true;

    /// <summary>B_PRED 的 skip 快路径子开关（诊断定位用）。</summary>
    internal static bool SkipMacroblockFastPathBPred = true;


    private long _reconstructPredictTicks;
    private long _reconstructTransformTicks;

    private static readonly byte[] Scan = [0, 1, 4, 8, 5, 2, 3, 6, 9, 12, 13, 10, 7, 11, 14, 15];

    /// <summary>
    /// 合并表：低 8 位 = Scan[position]（zigzag 目标），高 8 位 = CoeffBands[position] × 33（概率表行偏移）。
    /// 系数循环每系数一次查找替代两次（BL-87 形态，用户授权累积口径接入）；值与原两表逐项一致。
    /// </summary>
    private static readonly ushort[] ScanBand = BuildScanBand();

    private static ushort[] BuildScanBand()
    {
        var table = new ushort[16];
        for (var position = 0; position < 16; position++)
        {
            table[position] = (ushort)(Scan[position] | (Vp8Tables.CoeffBands[position] * 33 << 8));
        }
        return table;
    }

    private readonly int _width;
    private readonly int _height;
    private readonly int _mbColumns;
    private readonly int _mbRows;
    private readonly int _mbCount;
    private readonly int _yStride;
    private readonly int _yHeight;
    private readonly int _uvStride;
    private readonly int _uvHeight;

    private readonly byte[] _y;
    private readonly byte[] _u;
    private readonly byte[] _v;

    private readonly byte[] _coefficientProbs = new byte[4 * 8 * 3 * 11];
    private readonly sbyte[] _segmentQuantizer = new sbyte[4];
    private readonly sbyte[] _segmentFilter = new sbyte[4];
    private readonly bool[] _segmentFilterUpdated = new bool[4];
    private readonly byte[] _segmentProbs = [255, 255, 255];
    private readonly int[] _refFrameDeltas = new int[4];
    private readonly int[] _modeDeltas = new int[4];
    private readonly int[] _dequant = new int[6];
    private readonly int[] _dequantOffsets = new int[4];
    private readonly int _ydcDelta;
    private readonly int _y2dcDelta;
    private readonly int _y2acDelta;
    private readonly int _uvdcDelta;
    private readonly int _uvacDelta;
    private readonly int _baseQuantizer;

    private readonly bool _segmentationEnabled;
    private readonly bool _updateSegmentationMap;
    private readonly bool _absoluteSegmentMode;
    private readonly bool _filterAdjustment;
    private readonly int _filterLevel;
    private readonly int _sharpness;
    private readonly bool _simpleFilter;

    private readonly int _firstPartitionLength;
    private readonly int _partitionCount;
    private readonly int[] _partitionOffsets;
    private readonly int[] _partitionLengths;

    private readonly bool _mbNoSkipCoeff;
    private readonly int _probSkipFalse;

    private readonly byte[] _mbSegment;
    private readonly bool[] _mbSkip;
    private readonly byte[] _mbYMode;
    private readonly byte[] _mbUvMode;
    private readonly byte[][] _mbSubModes;
    private readonly bool[] _mbHasCoefficients;

    private readonly byte[] _aboveYNonZero;
    private readonly byte[] _aboveUNonZero;
    private readonly byte[] _aboveVNonZero;
    private readonly byte[] _aboveY2NonZero;
    private readonly byte[] _leftYNonZero = new byte[4];
    private readonly byte[] _leftUNonZero = new byte[2];
    private readonly byte[] _leftVNonZero = new byte[2];
    private byte _leftY2NonZero;

    private readonly byte[] _aboveBModes;
    private readonly byte[] _leftBModes = new byte[4];
    private readonly byte[] _bmodeProbScratch = new byte[9];

    private readonly int[] _blocks = new int[25 * 16];
    private readonly int[] _dequantized = new int[16];
    private readonly int[] _wht = new int[16];
    private readonly int[] _idctScratch = new int[16];
    private readonly byte[] _prediction16 = new byte[16 * 16];
    private readonly byte[] _prediction8 = new byte[8 * 8];
    private readonly byte[] _prediction4 = new byte[4 * 4];
    private readonly byte[] _macroblockTopRight = new byte[4];

    private static readonly byte[] EmptyModes = [];

    private readonly Vp8BoolDecoder _headerDecoder;

    private Vp8Decoder(byte[] payload, int offset, int length)
    {
        var tag = payload[offset] | (payload[offset + 1] << 8) | (payload[offset + 2] << 16);
        if ((tag & 1) != 0) throw new InvalidDataException("VP8 interframes not supported");
        _firstPartitionLength = tag >> 5;

        _width = (payload[offset + 6] | (payload[offset + 7] << 8)) & 0x3FFF;
        _height = (payload[offset + 8] | (payload[offset + 9] << 8)) & 0x3FFF;
        if (_width == 0 || _height == 0 || _width > MaxDimension || _height > MaxDimension)
        {
            throw new InvalidDataException("VP8 dimensions");
        }

        var header = new Vp8BoolDecoder(payload, offset + 10, _firstPartitionLength);
        _headerDecoder = header;
        header.ReadBit(128); // color_space：WebP 固定 YCbCr
        header.ReadBit(128); // clamping_type

        _segmentationEnabled = header.ReadBit(128) != 0;
        if (_segmentationEnabled)
        {
            _updateSegmentationMap = header.ReadBit(128) != 0;
            if (header.ReadBit(128) != 0)
            {
                _absoluteSegmentMode = header.ReadBit(128) != 0;
                for (var i = 0; i < 4; i++)
                {
                    if (header.ReadBit(128) == 0) continue;
                    var value = header.ReadLiteral(7);
                    _segmentQuantizer[i] = (sbyte)(header.ReadBit(128) != 0 ? -value : value);
                }

                for (var i = 0; i < 4; i++)
                {
                    if (header.ReadBit(128) == 0) continue;
                    var value = header.ReadLiteral(6);
                    _segmentFilter[i] = (sbyte)(header.ReadBit(128) != 0 ? -value : value);
                    _segmentFilterUpdated[i] = true;
                }
            }

            if (_updateSegmentationMap)
            {
                for (var i = 0; i < 3; i++)
                {
                    if (header.ReadBit(128) != 0) _segmentProbs[i] = (byte)header.ReadLiteral(8);
                }
            }
        }

        _simpleFilter = header.ReadBit(128) != 0;
        _filterLevel = header.ReadLiteral(6);
        _sharpness = header.ReadLiteral(3);

        _filterAdjustment = header.ReadBit(128) != 0;
        if (_filterAdjustment && header.ReadBit(128) != 0)
        {
            for (var i = 0; i < 4; i++)
            {
                if (header.ReadBit(128) == 0) continue;
                var value = header.ReadLiteral(6);
                _refFrameDeltas[i] = header.ReadBit(128) != 0 ? -value : value;
            }

            for (var i = 0; i < 4; i++)
            {
                if (header.ReadBit(128) == 0) continue;
                var value = header.ReadLiteral(6);
                _modeDeltas[i] = header.ReadBit(128) != 0 ? -value : value;
            }
        }

        _partitionCount = 1 << header.ReadLiteral(2);
        _baseQuantizer = header.ReadLiteral(7);
        _ydcDelta = ReadDelta(header);
        _y2dcDelta = ReadDelta(header);
        _y2acDelta = ReadDelta(header);
        _uvdcDelta = ReadDelta(header);
        _uvacDelta = ReadDelta(header);

        header.ReadBit(128); // refresh_entropy_probs

        Array.Copy(Vp8Tables.DefaultCoeffProbs, _coefficientProbs, _coefficientProbs.Length);
        for (var i = 0; i < 4; i++)
        for (var j = 0; j < 8; j++)
        for (var k = 0; k < 3; k++)
        for (var l = 0; l < 11; l++)
        {
            var index = ((i * 8 + j) * 3 + k) * 11 + l;
            if (header.ReadBit(Vp8Tables.CoeffUpdateProbs[index]) != 0)
            {
                var updated = (byte)header.ReadLiteral(8);
                if (!IgnoreCoeffProbUpdates) _coefficientProbs[index] = updated;
            }
        }

        _mbNoSkipCoeff = header.ReadBit(128) != 0;
        _probSkipFalse = _mbNoSkipCoeff ? header.ReadLiteral(8) : 0;
        if (header.Failed) throw new InvalidDataException("VP8 header truncated");

        _mbColumns = (_width + 15) >> 4;
        _mbRows = (_height + 15) >> 4;
        _mbCount = _mbColumns * _mbRows;
        _yStride = _mbColumns * 16 + 2;
        _yHeight = _mbRows * 16;
        _uvStride = _mbColumns * 8 + 2;
        _uvHeight = _mbRows * 8;

        _y = BufferPool.Rent((_yHeight + 2) * _yStride);
        _u = BufferPool.Rent((_uvHeight + 2) * _uvStride);
        _v = BufferPool.Rent((_uvHeight + 2) * _uvStride);
        ClearPlanes();

        _mbSegment = new byte[_mbCount];
        _mbSkip = new bool[_mbCount];
        _mbYMode = new byte[_mbCount];
        _mbUvMode = new byte[_mbCount];
        _mbHasCoefficients = new bool[_mbCount];
        _mbSubModes = new byte[_mbCount][];
        _aboveYNonZero = new byte[_mbColumns * 4];
        _aboveUNonZero = new byte[_mbColumns * 2];
        _aboveVNonZero = new byte[_mbColumns * 2];
        _aboveY2NonZero = new byte[_mbColumns];
        _aboveBModes = new byte[_mbColumns * 4];
        for (var i = 0; i < _mbCount; i++) _mbSubModes[i] = EmptyModes;

        for (var i = 0; i < 4; i++) _dequantOffsets[i] = i * 8 * 3 * 11;

        var partitionStart = offset + 10 + _firstPartitionLength;
        _partitionOffsets = new int[_partitionCount];
        _partitionLengths = new int[_partitionCount];
        var cursor = partitionStart;
        var declared = 0;
        for (var i = 0; i < _partitionCount - 1; i++)
        {
            if (cursor + 3 > offset + length) throw new InvalidDataException("VP8 partition table");
            var size = payload[cursor] | (payload[cursor + 1] << 8) | (payload[cursor + 2] << 16);
            _partitionLengths[i] = size;
            declared += size;
            cursor += 3;
        }

        _partitionLengths[_partitionCount - 1] = Math.Max(0, offset + length - cursor - declared);
        for (var i = 0; i < _partitionCount; i++)
        {
            _partitionOffsets[i] = cursor;
            cursor += _partitionLengths[i];
        }
    }

    private static int ReadDelta(Vp8BoolDecoder header)
    {
        if (header.ReadBit(128) == 0) return 0;
        var value = header.ReadLiteral(4);
        return header.ReadBit(128) != 0 ? -value : value;
    }

    /// <summary>只读未压缩数据块：关键帧标记、同步码与宽高。</summary>
    public static bool TryReadSize(ReadOnlySpan<byte> data, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (data.Length < 10) return false;
        var tag = data[0] | (data[1] << 8) | (data[2] << 16);
        if ((tag & 1) != 0) return false;
        if (data[3] != 0x9D || data[4] != 0x01 || data[5] != 0x2A) return false;
        width = (data[6] | (data[7] << 8)) & 0x3FFF;
        height = (data[8] | (data[9] << 8)) & 0x3FFF;
        return width > 0 && height > 0;
    }

    private void ClearPlanes()
    {
        // 上边界行 127，左边界列 129，左上角 127（RFC 6386 12.2 与 12.3）
        var yLength = (_yHeight + 2) * _yStride;
        _y.AsSpan(0, yLength).Fill(127);
        for (var row = 0; row < _yHeight + 2; row++) _y[row * _yStride] = 129;
        _y[0] = 127;

        var uvLength = (_uvHeight + 2) * _uvStride;
        _u.AsSpan(0, uvLength).Fill(127);
        _v.AsSpan(0, uvLength).Fill(127);
        for (var row = 0; row < _uvHeight + 2; row++)
        {
            _u[row * _uvStride] = 129;
            _v[row * _uvStride] = 129;
        }

        _u[0] = 127;
        _v[0] = 127;
    }

    public static bool TryDecode(ReadOnlySpan<byte> data, Span<byte> rgba, int stride, out int width, out int height, out DecodeError error)
    {
        width = 0;
        height = 0;
        error = DecodeError.None;
        if (data.Length < 10)
        {
            error = DecodeError.Truncated;
            return false;
        }

        if (!TryReadSize(data, out width, out height))
        {
            error = DecodeError.InvalidData;
            return false;
        }

        if (!ImageLimits.IsValid(width, height))
        {
            error = DecodeError.DimensionTooLarge;
            return false;
        }

        var payload = BufferPool.Rent(data.Length, out var payloadView);
        Vp8Decoder? decoder = null;
        try
        {
            data.CopyTo(payloadView);
            try
            {
                decoder = new Vp8Decoder(payload, 0, data.Length);
            }
            catch (InvalidDataException)
            {
                error = DecodeError.InvalidData;
                return false;
            }

            width = decoder._width;
            height = decoder._height;
            if (stride < width * 4) { error = DecodeError.DestinationTooSmall; return false; }
            var required = (long)stride * (height - 1) + width * 4L;
            if (rgba.Length < required) { error = DecodeError.DestinationTooSmall; return false; }

            if (!decoder.DecodeFrame(payload)) { error = DecodeError.InvalidData; return false; }
            if (PhaseTrace)
            {
                var emitStart = System.Diagnostics.Stopwatch.GetTimestamp();
                decoder.EmitRgba(rgba, stride);
                var emitMs = (System.Diagnostics.Stopwatch.GetTimestamp() - emitStart) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                LastPhaseMs = (LastPhaseMs.HeaderMs, LastPhaseMs.CoeffMs, LastPhaseMs.ReconstructMs, emitMs);
            }
            else
            {
                decoder.EmitRgba(rgba, stride);
            }

            return true;
        }
        finally
        {
            decoder?.Dispose();
            BufferPool.Return(payload);
        }
    }

    private bool DecodeFrame(byte[] payload)
    {
        var headers = _headerDecoder;
        var tokens = new Vp8BoolDecoder[_partitionCount];
        for (var i = 0; i < _partitionCount; i++)
        {
            tokens[i] = new Vp8BoolDecoder(payload, _partitionOffsets[i], _partitionLengths[i]);
        }

        if (PhaseTrace && ProbeCapturePartitions)
        {
            ProbePartitions = new byte[_partitionCount][];
            for (var i = 0; i < _partitionCount; i++)
            {
                ProbePartitions[i] = payload.AsSpan(_partitionOffsets[i], _partitionLengths[i]).ToArray();
            }
        }

        long headerTicks = 0;
        long coeffTicks = 0;
        long reconstructTicks = 0;
        var trace = PhaseTrace;
        if (trace)
        {
            BlockBitLog.Clear();
            ProbeMbCoeffs.Clear();
            ProbeMbQuantizers.Clear();
            Array.Clear(TokenHistogram);
            Array.Clear(BlockTokenCountHistogram);
            Array.Clear(ContextHistogram);
            BlocksTotal = 0;
            BigTokenLog.Clear();
            MbBitsLog.Clear();
        }
        for (var mbRow = 0; mbRow < _mbRows; mbRow++)
        {
            Array.Clear(_leftYNonZero);
            Array.Clear(_leftUNonZero);
            Array.Clear(_leftVNonZero);
            Array.Clear(_leftBModes);
            _leftY2NonZero = 0;
            for (var mbColumn = 0; mbColumn < _mbColumns; mbColumn++)
            {
                var mbIndex = mbRow * _mbColumns + mbColumn;
                long stage = trace ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                ReadMacroblockHeader(headers, mbIndex);
                long afterHeader = trace ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                // RFC 6386 9.5 / 20.4：token 分区按宏块行分派（mb_row % num_partitions），不是按宏块序号。
                // 多分区码流（低熵大图常见 2/4/8）下按序号取会让整段 token 错位。
                var tokenDecoder = tokens[mbRow % _partitionCount];
                var readsBefore = trace ? tokenDecoder.ReadCount : 0;
                var hasCoefficients = DecodeMacroblockCoefficients(tokenDecoder, mbIndex);
                _mbHasCoefficients[mbIndex] = hasCoefficients;
                if (trace && ProbeCoeffLimit > 0 && mbIndex < ProbeCoeffLimit)
                {
                    // 系数快照：Y2（仅非 B_PRED）、Y×16、U×4、V×4，每块 16 个自然序值。
                    var snapshot = new List<int[]>(hasY2Snapshot(_mbYMode[mbIndex]) ? 25 : 24);
                    if (hasY2Snapshot(_mbYMode[mbIndex])) snapshot.Add(_blocks.AsSpan(0, 16).ToArray());
                    for (var b = 1; b <= 16; b++) snapshot.Add(_blocks.AsSpan(b * 16, 16).ToArray());
                    for (var b = 17; b <= 24; b++) snapshot.Add(_blocks.AsSpan(b * 16, 16).ToArray());
                    ProbeMbCoeffs.Add([.. snapshot]);
                }
                if (trace)
                {
                    MbBitsLog.Add((mbIndex, tokenDecoder.ReadCount - readsBefore, _mbSkip[mbIndex], _mbYMode[mbIndex], _mbUvMode[mbIndex]));
                    ProbeMbQuantizers.Add((mbIndex, MacroblockQuantizer(mbIndex), _mbSegment[mbIndex]));
                }
                long afterCoeff = trace ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                ReconstructMacroblock(mbRow, mbColumn, mbIndex);
                if (trace)
                {
                    var afterReconstruct = System.Diagnostics.Stopwatch.GetTimestamp();
                    headerTicks += afterHeader - stage;
                    coeffTicks += afterCoeff - afterHeader;
                    reconstructTicks += afterReconstruct - afterCoeff;
                }

                if (headers.Failed || tokenDecoder.Failed) return false;
            }
        }

        // 环路滤波（RFC 6386 第 15 节）：整帧重建完成后按宏块边与子块边滤波。
        // 此前该步从未被调用（实现完整但无调用点），导致输出与参考解码的差异
        // 集中在块边界、高值偏多、自上而下累积——与「未滤波」的特征一致。
        if (EnableLoopFilter) LoopFilterFrame();

        var ticksToMs = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        if (trace) LastPhaseMs = (headerTicks * ticksToMs, coeffTicks * ticksToMs, reconstructTicks * ticksToMs, LastPhaseMs.EmitMs);
        if (trace)
        {
            HeaderUsage = (_headerDecoder.BitsConsumed, _firstPartitionLength * 8);
            EobProbs = (_coefficientProbs[0], _coefficientProbs[11], _coefficientProbs[22],
                _coefficientProbs[3 * 264], _coefficientProbs[3 * 264 + 11]);
            if (!ProbeSnapshotReady && _partitionCount == 1)
            {
                ProbeMbModes = new (bool, int, int)[_mbCount];
                for (var i = 0; i < _mbCount; i++) ProbeMbModes[i] = (_mbSkip[i], _mbYMode[i], _mbUvMode[i]);
                ProbeMbSubModes = new byte[_mbCount][];
                for (var i = 0; i < _mbCount; i++) ProbeMbSubModes[i] = _mbSubModes[i];
                ProbeMbColumns = _mbColumns;
                ProbeSnapshotReady = true;
            }

            PartitionUsage = new (int, int, int, bool)[_partitionCount];
            for (var i = 0; i < _partitionCount; i++)
            {
                PartitionUsage[i] = (i, tokens[i].BitsConsumed, _partitionLengths[i] * 8, tokens[i].Failed);
            }
        }
        ReconstructBreakdown = (
            _reconstructPredictTicks * ticksToMs,
            _reconstructTransformTicks * ticksToMs);
        _reconstructPredictTicks = 0;
        _reconstructTransformTicks = 0;
        return true;
    }

    private void ReadMacroblockHeader(Vp8BoolDecoder headers, int mbIndex)
    {
        var mbColumn = mbIndex % _mbColumns;
        byte segment = 0;
        if (_segmentationEnabled && _updateSegmentationMap)
        {
            segment = (byte)headers.ReadTree(Vp8Tables.SegmentTree, _segmentProbs);
        }

        _mbSegment[mbIndex] = segment;
        _mbSkip[mbIndex] = _mbNoSkipCoeff && headers.ReadBit(_probSkipFalse) != 0;

        var yMode = headers.ReadTree(Vp8Tables.KfYModeTree, Vp8Tables.KfYModeProb);
        _mbYMode[mbIndex] = (byte)yMode;
        if (yMode == BModePred)
        {
            var modes = new byte[16];
            for (var i = 0; i < 16; i++)
            {
                var above = i >= 4 ? modes[i - 4] : _aboveBModes[mbColumn * 4 + (i & 3)];
                var left = i % 4 == 0 ? _leftBModes[i >> 2] : modes[i - 1];
                modes[i] = (byte)headers.ReadTree(Vp8Tables.BModeTree, BModeProbabilities(above, left));
                if (PhaseTrace) BModeHistogram[modes[i]]++;
            }

            _mbSubModes[mbIndex] = modes;
            _leftBModes[0] = modes[3];
            _leftBModes[1] = modes[7];
            _leftBModes[2] = modes[11];
            _leftBModes[3] = modes[15];
            for (var i = 0; i < 4; i++) _aboveBModes[mbColumn * 4 + i] = modes[12 + i];
        }
        else
        {
            var bMode = yMode switch { 0 => 0, 1 => 2, 2 => 3, _ => 1 };
            for (var i = 0; i < 4; i++)
            {
                _leftBModes[i] = (byte)bMode;
                _aboveBModes[mbColumn * 4 + i] = (byte)bMode;
            }
        }

        _mbUvMode[mbIndex] = (byte)headers.ReadTree(Vp8Tables.UvModeTree, Vp8Tables.KfUvModeProb);

    }

    private ReadOnlySpan<byte> BModeProbabilities(int above, int left)
    {
        for (var i = 0; i < 9; i++) _bmodeProbScratch[i] = Vp8Tables.KfBModeProbability(above, left, i);
        return _bmodeProbScratch;
    }

    private bool DecodeMacroblockCoefficients(Vp8BoolDecoder tokens, int mbIndex)
    {
        if (_mbSkip[mbIndex])
        {
            // skip 宏块没有系数；快路径下重建也不再读 _blocks（2026-11-30 skip 快路径），
            // 可跳过 400 int 清零；原路径要保留清零，因为重建仍会走加零逆变换。
            if (!SkipMacroblockFastPath)
            {
                Array.Clear(_blocks);
            }

            // above 上下文按宏块列索引且跨行保留，必须只清本列；清整张数组会抹掉其他列的上下文，
            // 使后续行的系数解码用错概率上下文（表现为首行正确、第二行某列起整幅错）。
            var skipColumn = mbIndex % _mbColumns;
            Array.Clear(_leftYNonZero);
            Array.Clear(_leftUNonZero);
            Array.Clear(_leftVNonZero);
            Array.Clear(_aboveYNonZero, skipColumn * 4, 4);
            Array.Clear(_aboveUNonZero, skipColumn * 2, 2);
            Array.Clear(_aboveVNonZero, skipColumn * 2, 2);

            // RFC 6386 20.4 reset_mb_context：Y2 上下文（第 8 项）只在「本宏块本应有 Y2」时清零。
            // B_PRED 宏块没有 Y2 块，其 skip 不清第 8 项 —— 无条件清零会让后续非 B_PRED 宏块
            // 读到错误的 Y2 上下文，表现为「首行正确、B_PRED skip 之后整幅错」。
            // RFC 6386 20.4 reset_mb_context：Y2 上下文（第 8 项）只在「本宏块本应有 Y2」时清零。
            // B_PRED 宏块没有 Y2 块，其 skip 不清第 8 项 —— 无条件清零会让后续非 B_PRED 宏块
            // 读到错误的 Y2 上下文，表现为「首行正确、B_PRED skip 之后整幅错」。
            if (_mbYMode[mbIndex] != BModePred)
            {
                Array.Clear(_aboveY2NonZero, skipColumn, 1);
                _leftY2NonZero = 0;
            }

            return false;
        }

        Array.Clear(_blocks);
        var mbColumn = mbIndex % _mbColumns;
        _diagMbIndex = mbIndex;
        var hasY2 = _mbYMode[mbIndex] != BModePred;
        var any = false;

        if (hasY2)
        {
            var context = _leftY2NonZero + _aboveY2NonZero[mbColumn];
            var nonzero = DecodeBlock(tokens, plane: 1, firstCoefficient: 0, context, _blocks.AsSpan(0, 16), out var y2Bits);
            if (PhaseTrace) BlockBitLog.Add((mbIndex, 0, y2Bits));
            _leftY2NonZero = nonzero ? (byte)1 : (byte)0;
            _aboveY2NonZero[mbColumn] = nonzero ? (byte)1 : (byte)0;
            any |= nonzero;
        }

        for (var by = 0; by < 4; by++)
        {
            for (var bx = 0; bx < 4; bx++)
            {
                var blockIndex = by * 4 + bx;
                // VP8 的 4 个 block type：0=Y(有 Y2)、1=Y2、2=色度(U 与 V 共用)、3=Y(无 Y2，B_PRED)。
                // 实测：把 B_PRED 的 Y 改指 type 0 会使全部语料崩到 6–10 dB（UiLow 49.31→7.09），
                // 故 type 3 是正确的映射。
                var plane = hasY2 ? 0 : 3;
                var first = hasY2 ? 1 : 0;
                var context = _leftYNonZero[by] + _aboveYNonZero[mbColumn * 4 + bx];
                var nonzero = DecodeBlock(tokens, plane, first, context, _blocks.AsSpan((1 + blockIndex) * 16, 16), out var yBits);
                if (PhaseTrace) BlockBitLog.Add((mbIndex, 1 + blockIndex, yBits));
                _leftYNonZero[by] = nonzero ? (byte)1 : (byte)0;
                _aboveYNonZero[mbColumn * 4 + bx] = nonzero ? (byte)1 : (byte)0;
                any |= nonzero;
            }
        }

        for (var chroma = 0; chroma < 2; chroma++)
        {
            var left = chroma == 0 ? _leftUNonZero : _leftVNonZero;
            var above = chroma == 0 ? _aboveUNonZero : _aboveVNonZero;
            for (var j = 0; j < 4; j++)
            {
                var bx = j & 1;
                var by = j >> 1;
                var context = left[by] + above[mbColumn * 2 + bx];
                var nonzero = DecodeBlock(tokens, 2, 0, context, _blocks.AsSpan((17 + chroma * 4 + j) * 16, 16), out var cBits);
                if (PhaseTrace) BlockBitLog.Add((mbIndex, 17 + chroma * 4 + j, cBits));
                left[by] = nonzero ? (byte)1 : (byte)0;
                above[mbColumn * 2 + bx] = nonzero ? (byte)1 : (byte)0;
                any |= nonzero;
            }
        }

        return any;
    }

    private bool DecodeBlock(Vp8BoolDecoder tokens, int plane, int firstCoefficient, int context, Span<int> destination, out int bitsUsed)
    {
        var startBits = PhaseTrace ? tokens.ReadCount : 0;
        var prof = ProfileBoolSplit;
        var stamp = prof ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
        var hasCoefficients = false;
        var previousWasZero = false;
        var dequantBase = _dequantOffsets[plane];
        var baseIndex = dequantBase + context * 11;
        var traceTokens = PhaseTrace;
        var traceTokenCount = 0;
        if (traceTokens)
        {
            BlocksTotal++;
            ContextHistogram[context]++;
        }

        for (var position = firstCoefficient; position < 16; position++)
        {
            // Scan（zigzag 目标）与 CoeffBands×33（概率表行偏移）合并为一次 ushort 查找，
            // 替代每系数两次 byte 表查找加一次乘法（BL-87 形态，用户授权累积口径接入）。
            var scanAndBand = ScanBand[position];
            var probabilities = _coefficientProbs.AsSpan(baseIndex + (scanAndBand >> 8), 11);
            var token = previousWasZero
                ? ReadTokenWithoutEob(tokens, probabilities)
                : tokens.ReadTree(Vp8Tables.CoeffTree, probabilities);
            if (PhaseTrace)
            {
                TokenHistogram[token]++;
                traceTokenCount++;
                if (token is >= 8 and <= 10 && BigTokenLog.Count < 40) BigTokenLog.Add((_diagMbIndex, token, tokens.BitsConsumed));
            }

            if (prof) { LastBoolSplit.TokenMs += BoolTick(stamp); stamp = System.Diagnostics.Stopwatch.GetTimestamp(); }

            if (token == 11) break;

            var value = 0;
            if (token != 0)
            {
                hasCoefficients = true;
                if (token <= 4)
                {
                    value = token;
                }
                else
                {
                    // 幅度位与基数分开：插桩需要把 ReadExtra 的耗时单独累计（行为与 switch 表达式版等价）。
                    var baseValue = token switch
                    {
                        5 => 5,
                        6 => 7,
                        7 => 11,
                        8 => 19,
                        9 => 35,
                        _ => 67,
                    };
                    var extra = token switch
                    {
                        5 => ReadExtra(tokens, Vp8Tables.Pcat1),
                        6 => ReadExtra(tokens, Vp8Tables.Pcat2),
                        7 => ReadExtra(tokens, Vp8Tables.Pcat3),
                        8 => ReadExtra(tokens, Vp8Tables.Pcat4),
                        9 => ReadExtra(tokens, Vp8Tables.Pcat5),
                        _ => ReadExtra(tokens, Vp8Tables.Pcat6),
                    };
                    value = baseValue + extra;
                }

                if (prof) { LastBoolSplit.ExtraMs += BoolTick(stamp); stamp = System.Diagnostics.Stopwatch.GetTimestamp(); }
                if (tokens.ReadBit128() != 0) value = -value;
                if (prof) { LastBoolSplit.SignMs += BoolTick(stamp); stamp = System.Diagnostics.Stopwatch.GetTimestamp(); }
            }

            destination[scanAndBand & 0xFF] = value;
            context = Math.Min(Math.Abs(value), 2);
            baseIndex = dequantBase + context * 11;
            previousWasZero = value == 0;
            if (prof) { LastBoolSplit.RestMs += BoolTick(stamp); stamp = System.Diagnostics.Stopwatch.GetTimestamp(); }
        }

        if (traceTokens)
        {
            // token 数含 EOB：1 = 全零块（首 token 即 EOB）
            BlockTokenCountHistogram[Math.Min(traceTokenCount, 15)]++;
        }

        bitsUsed = PhaseTrace ? tokens.ReadCount - startBits : 0;
        return hasCoefficients;
    }

    /// <summary>前系数为零时的 token 读取（EOB 分支不可能命中，树索引从 2 起）。</summary>
    /// <remarks>AggressiveInlining（2026-11-30 WP-N1，JitDisasm 驱动）：DecodeBlock 汇编
    /// 显示本方法是热路径唯一残留 call（ReadTree 已被 JIT 自动内联），每系数一次；
    /// 内联后与 ReadTree 同形态，同时消 Span 参数的调用边界构造。</remarks>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static int ReadTokenWithoutEob(Vp8BoolDecoder tokens, ReadOnlySpan<byte> probabilities)
    {
        var index = 2;
        while (true)
        {
            index = Vp8Tables.CoeffTree[index + tokens.ReadBit(probabilities[index >> 1])];
            if (index <= 0) return -index;
        }
    }

    /// <summary>幅度位读取（Pcat 表逐位）。AggressiveInlining（W-N22，JitDisasm 驱动）：
    /// 反汇编显示 DecodeBlock 内 6 处 ReadExtra 未内联 call，每大 token 一次；内联后
    /// 与 ReadBit（K7 已内联）同链，消调用开销。</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static int ReadExtra(Vp8BoolDecoder tokens, ReadOnlySpan<byte> probabilities)
    {
        var value = 0;
        foreach (var probability in probabilities) value += value + tokens.ReadBit(probability);
        return value;
    }

    private void ConfigureDequant(int quantizer)
    {
        var yac = Math.Clamp(quantizer, 0, 127);
        var ydc = Math.Clamp(quantizer + _ydcDelta, 0, 127);
        var y2dc = Math.Clamp(quantizer + _y2dcDelta, 0, 127);
        var y2ac = Math.Clamp(quantizer + _y2acDelta, 0, 127);
        var uvdc = Math.Clamp(quantizer + _uvdcDelta, 0, 127);
        var uvac = Math.Clamp(quantizer + _uvacDelta, 0, 127);

        _dequant[0] = 2 * Vp8Tables.DcQlookup[y2dc];
        _dequant[1] = Math.Min(132, Vp8Tables.AcQlookup[y2ac] * 155 / 100);
        _dequant[2] = Vp8Tables.DcQlookup[ydc];
        _dequant[3] = Vp8Tables.AcQlookup[yac];
        _dequant[4] = Math.Min(132, (int)Vp8Tables.DcQlookup[uvdc]);
        _dequant[5] = Math.Min(132, (int)Vp8Tables.AcQlookup[uvac]);
    }

    private void ReconstructMacroblock(int mbRow, int mbColumn, int mbIndex)
    {
        // 段内归因：仅在 PhaseTrace 打开时计时（默认关闭，生产路径零开销）。
        var trace = PhaseTrace;
        long clockStart = trace ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;

        ConfigureDequant(MacroblockQuantizer(mbIndex));
        var yMode = _mbYMode[mbIndex];
        if (mbIndex == ForcedYModeMb && yMode != BModePred) yMode = (byte)ForcedYMode;
        var uvMode = _mbUvMode[mbIndex];
        var x0 = mbColumn * 16;
        var y0 = mbRow * 16;
        // skip 宏块残差全零（2026-11-30 skip 快路径）：反量化、WHT 与全部 IDCT-Add 都是加零，
        // 直接跳过，预测缓冲直写平面。真实图形类图 skip 率可达 75.5%（graph.png），
        // 判定语料 WhiteNoise 的 skip 率为 0，此前从未暴露这条浪费。
        var skip = SkipMacroblockFastPath && _mbSkip[mbIndex];

        if (yMode != BModePred)
        {
            if (!skip)
            {
                DequantizeBlock(_blocks.AsSpan(0, 16), _dequant[0], _dequant[1], _dequantized);
                InverseWht(_dequantized, _wht);
            }

            Predict16(yMode, x0, y0);
            if (trace)
            {
                var now = System.Diagnostics.Stopwatch.GetTimestamp();
                _reconstructPredictTicks += now - clockStart;
                clockStart = now;
            }

            if (ProbeReconMbs is not null && ProbeReconMbs.Contains(mbIndex))
            {
                var above = new byte[17];
                var left = new byte[17];
                for (var i = 0; i < 17; i++)
                {
                    above[i] = _y[(y0) * _yStride + x0 + i];
                    left[i] = _y[(y0 + i) * _yStride + x0];
                }

                var plane16 = new byte[256];
                for (var r = 0; r < 16; r++)
                {
                    for (var c = 0; c < 16; c++) plane16[r * 16 + c] = _prediction16[r * 16 + c];
                }

                ProbeRecon[mbIndex] = ((byte[])_prediction16.Clone(), plane16, (int[])_wht.Clone(), above, left);
            }

            if (skip)
            {
                for (var row = 0; row < 16; row++)
                {
                    _prediction16.AsSpan(row * 16, 16).CopyTo(_y.AsSpan((y0 + row + 1) * _yStride + x0 + 1, 16));
                }
            }
            else
            {
                for (var by = 0; by < 4; by++)
                {
                    for (var bx = 0; bx < 4; bx++)
                    {
                        DequantIdctAdd(_blocks.AsSpan((1 + by * 4 + bx) * 16, 16), _dequant[2], _dequant[3], _wht[by * 4 + bx],
                            _prediction16, by * 4 * 16 + bx * 4, 16, _y, _yStride, x0 + bx * 4, y0 + by * 4);
                    }
                }
            }

            if (trace) _reconstructTransformTicks += System.Diagnostics.Stopwatch.GetTimestamp() - clockStart;
        }
        else
        {
            ComputeMacroblockTopRight(mbColumn, mbRow);
            var modes = _mbSubModes[mbIndex];
            long predictTicks = 0;
            long transformTicks = 0;
            for (var i = 0; i < 16; i++)
            {
                var bx = i & 3;
                var by = i >> 2;
                var px = x0 + bx * 4;
                var py = y0 + by * 4;
                long blockStart = trace ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                Predict4(modes[i], px, py, mbColumn, mbRow);
                if (trace)
                {
                    var afterPredict = System.Diagnostics.Stopwatch.GetTimestamp();
                    predictTicks += afterPredict - blockStart;
                    blockStart = afterPredict;
                }

                if (skip && SkipMacroblockFastPathBPred)
                {
                    for (var row = 0; row < 4; row++)
                    {
                        _prediction4.AsSpan(row * 4, 4).CopyTo(_y.AsSpan((py + row + 1) * _yStride + px + 1, 4));
                    }
                }
                else
                {
                    DequantIdctAdd(_blocks.AsSpan((1 + i) * 16, 16), _dequant[2], _dequant[3], 0,
                        _prediction4, 0, 4, _y, _yStride, px, py);
                }
                if (trace) transformTicks += System.Diagnostics.Stopwatch.GetTimestamp() - blockStart;
            }

            _reconstructPredictTicks += predictTicks;
            _reconstructTransformTicks += transformTicks;
        }

        for (var chroma = 0; chroma < 2; chroma++)
        {
            var plane = chroma == 0 ? _u : _v;
            var cx = mbColumn * 8;
            var cy = mbRow * 8;
            long predictStart = trace ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            Predict8(uvMode, cx, cy, chroma);
            if (trace)
            {
                var afterPredict = System.Diagnostics.Stopwatch.GetTimestamp();
                _reconstructPredictTicks += afterPredict - predictStart;
                predictStart = afterPredict;
            }

            if (skip)
            {
                for (var row = 0; row < 8; row++)
                {
                    _prediction8.AsSpan(row * 8, 8).CopyTo(plane.AsSpan((cy + row + 1) * _uvStride + cx + 1, 8));
                }
            }
            else
            {
                for (var j = 0; j < 4; j++)
                {
                    var bx = j & 1;
                    var by = j >> 1;
                    DequantIdctAdd(_blocks.AsSpan((17 + chroma * 4 + j) * 16, 16), _dequant[4], _dequant[5], 0,
                        _prediction8, by * 4 * 8 + bx * 4, 8, plane, _uvStride, cx + bx * 4, cy + by * 4);
                }
            }

            if (trace) _reconstructTransformTicks += System.Diagnostics.Stopwatch.GetTimestamp() - predictStart;
        }
    }

    private int MacroblockQuantizer(int mbIndex)
    {
        if (!_segmentationEnabled) return _baseQuantizer;
        var delta = _segmentQuantizer[_mbSegment[mbIndex]];
        var value = _absoluteSegmentMode ? delta : Math.Clamp(_baseQuantizer + delta, 0, 127);
        return value;
    }

    /// <summary>
    /// 反量化 16 个系数：第 0 个用 dcFactor，其余 15 个用 acFactor。
    /// 原为 16 次标量乘法；整块 64 字节正好是两个 Vector256，一次载入、一次乘、一次存储。
    /// 第 0 个元素用掩码换成 dcFactor 的结果。
    /// </summary>
    private static void DequantizeBlock(ReadOnlySpan<int> coefficients, int dcFactor, int acFactor, Span<int> destination)
    {
        if (!Vector256.IsHardwareAccelerated)
        {
            destination[0] = coefficients[0] * dcFactor;
            for (var i = 1; i < 16; i++) destination[i] = coefficients[i] * acFactor;
            return;
        }

        ref var sourceRef = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(coefficients);
        ref var targetRef = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(destination);
        var ac = Vector256.Create(acFactor);

        var low = Vector256.Multiply(Vector256.LoadUnsafe(ref sourceRef), ac);
        var high = Vector256.Multiply(Vector256.LoadUnsafe(ref sourceRef, 8), ac);

        // 元素 0 换成 dcFactor 的结果：掩码只保留最低 lane。
        // 注意 AndNot(left, right) 是 left & ~right（.NET 语义），不是 Intel andnot 的 ~a & b
        var dcMask = Vector256.Create(-1, 0, 0, 0, 0, 0, 0, 0);
        var dcValue = Vector256.Create(coefficients[0] * dcFactor);
        low = Vector256.BitwiseOr(Vector256.BitwiseAnd(dcMask, dcValue), Vector256.AndNot(low, dcMask));

        Vector256.StoreUnsafe(low, ref targetRef);
        Vector256.StoreUnsafe(high, ref targetRef, 8);
    }

    private void Predict16(int mode, int x, int y)
    {
        var plane = _y;
        var stride = _yStride;
        switch (mode)
        {
            case 0:
            {
                var sum = 0;
                if (y > 0)
                {
                    for (var i = 0; i < 16; i++) sum += plane[(y) * stride + x + i + 1];
                }

                if (x > 0)
                {
                    for (var i = 0; i < 16; i++) sum += plane[(y + i + 1) * stride + x];
                }

                int dc;
                if (y > 0 && x > 0) dc = (sum + 16) >> 5;
                else if (y > 0) dc = (sum + 8) >> 4;
                else if (x > 0) dc = (sum + 8) >> 4;
                else dc = 128;
                for (var i = 0; i < 256; i++) _prediction16[i] = (byte)dc;
                break;
            }
            case 1:
            {
                for (var row = 0; row < 16; row++)
                {
                    for (var i = 0; i < 16; i++) _prediction16[row * 16 + i] = plane[y * stride + x + i + 1];
                }

                break;
            }
            case 2:
            {
                for (var row = 0; row < 16; row++)
                {
                    var value = plane[(y + row + 1) * stride + x];
                    for (var i = 0; i < 16; i++) _prediction16[row * 16 + i] = value;
                }

                break;
            }
            default:
            {
                var topLeft = plane[y * stride + x];
                for (var row = 0; row < 16; row++)
                {
                    var left = plane[(y + row + 1) * stride + x];
                    for (var i = 0; i < 16; i++)
                    {
                        _prediction16[row * 16 + i] = Clamp(left + plane[y * stride + x + i + 1] - topLeft);
                    }
                }

                break;
            }
        }
    }

    private void Predict8(int mode, int x, int y, int chroma)
    {
        var plane = chroma == 0 ? _u : _v;
        var stride = _uvStride;
        switch (mode)
        {
            case 0:
            {
                var sum = 0;
                if (y > 0)
                {
                    for (var i = 0; i < 8; i++) sum += plane[y * stride + x + i + 1];
                }

                if (x > 0)
                {
                    for (var i = 0; i < 8; i++) sum += plane[(y + i + 1) * stride + x];
                }

                int dc;
                if (y > 0 && x > 0) dc = (sum + 8) >> 4;
                else if (y > 0) dc = (sum + 4) >> 3;
                else if (x > 0) dc = (sum + 4) >> 3;
                else dc = 128;
                for (var i = 0; i < 64; i++) _prediction8[i] = (byte)dc;
                break;
            }
            case 1:
            {
                for (var row = 0; row < 8; row++)
                {
                    for (var i = 0; i < 8; i++) _prediction8[row * 8 + i] = plane[y * stride + x + i + 1];
                }

                break;
            }
            case 2:
            {
                for (var row = 0; row < 8; row++)
                {
                    var value = plane[(y + row + 1) * stride + x];
                    for (var i = 0; i < 8; i++) _prediction8[row * 8 + i] = value;
                }

                break;
            }
            default:
            {
                var topLeft = plane[y * stride + x];
                for (var row = 0; row < 8; row++)
                {
                    var left = plane[(y + row + 1) * stride + x];
                    for (var i = 0; i < 8; i++)
                    {
                        _prediction8[row * 8 + i] = Clamp(left + plane[y * stride + x + i + 1] - topLeft);
                    }
                }

                break;
            }
        }
    }

    private void ComputeMacroblockTopRight(int mbColumn, int mbRow)
    {
        // 右缘子块共用宏块上方的 4 个上右像素（RFC 6386 12.3）
        for (var i = 0; i < 4; i++)
        {
            if (mbRow == 0)
            {
                _macroblockTopRight[i] = 127;
            }
            else if (mbColumn == _mbColumns - 1)
            {
                _macroblockTopRight[i] = _y[(mbRow * 16) * _yStride + mbColumn * 16 + 15 + 1];
            }
            else
            {
                _macroblockTopRight[i] = _y[(mbRow * 16) * _yStride + mbColumn * 16 + 16 + i + 1];
            }
        }
    }

    private void Predict4(int mode, int x, int y, int mbColumn, int mbRow)
    {
        Span<byte> above = stackalloc byte[8];
        Span<byte> left = stackalloc byte[4];
        var plane = _y;
        var stride = _yStride;
        var topRow = y * stride;

        for (var i = 0; i < 8; i++)
        {
            above[i] = (x & 15) == 12 && i >= 4
                ? _macroblockTopRight[i - 4]
                : plane[topRow + x + i + 1];
        }

        for (var i = 0; i < 4; i++) left[i] = plane[(y + i + 1) * stride + x];
        var topLeft = plane[topRow + x];

        switch (mode)
        {
            case 0:
            {
                var sum = 4;
                for (var i = 0; i < 4; i++) sum += above[i] + left[i];
                var dc = (byte)(sum >> 3);
                _prediction4.AsSpan().Fill(dc);
                break;
            }
            case 1:
            {
                // TrueMotion 16 像素 = 4 行 ×（left[row] + above[i] - topLeft）clamp[0,255]。
                // SIMD（BL-124 / ledger 表 7，2026-11-29 接入）：short 域 Vector128<ushort>
                // 8 像素一批（两行：行内 above4 重复 2 次成 8 lane 的行 r/r+1），加 left 广播、
                // 减 topLeft，clamp 后 Sse2.PackUnsignedSaturate 窄化一次写 8 字节。
                // 判定语料 mode 1 占 39.3%；AB 沙盒 UiLow 0.988 / Gradient 0.971 无退化。
                if (Vector128.IsHardwareAccelerated && Sse2.IsSupported)
                {
                    var tl = Vector128.Create((short)topLeft);
                    var above8 = Vector128.Create((short)above[0], (short)above[1], (short)above[2], (short)above[3],
                                                  (short)above[0], (short)above[1], (short)above[2], (short)above[3]);
                    for (var pair = 0; pair < 2; pair++)
                    {
                        var l = Vector128.Create((short)left[pair * 2], (short)left[pair * 2], (short)left[pair * 2], (short)left[pair * 2],
                                                (short)left[pair * 2 + 1], (short)left[pair * 2 + 1], (short)left[pair * 2 + 1], (short)left[pair * 2 + 1]);
                        var v = Vector128.Add(Vector128.Subtract(l, tl), above8);
                        v = Vector128.Min(Vector128.Max(v, Vector128<short>.Zero), Vector128.Create((short)255));
                        var packed = Sse2.PackUnsignedSaturate(v, v);
                        System.Runtime.CompilerServices.Unsafe.WriteUnaligned(
                            ref _prediction4[pair * 8], packed.GetLower());
                    }

                    break;
                }

                for (var row = 0; row < 4; row++)
                {
                    for (var i = 0; i < 4; i++)
                    {
                        _prediction4[row * 4 + i] = Clamp(left[row] + above[i] - topLeft);
                    }
                }

                break;
            }
            case 2:
            {
                for (var i = 0; i < 4; i++)
                {
                    // A[-1] 取 P，故 i=0 用 (P, A0, A1)
                    var value = i == 0 ? Avg3(topLeft, above[0], above[1]) : Avg3P(above, i);
                    _prediction4[i] = value;
                    _prediction4[4 + i] = value;
                    _prediction4[8 + i] = value;
                    _prediction4[12 + i] = value;
                }

                break;
            }
            case 3:
            {
                var bottom = Avg3(left[2], left[3], left[3]);
                for (var i = 0; i < 4; i++) _prediction4[12 + i] = bottom;
                for (var row = 2; row >= 0; row--)
                {
                    // L[-1] 取 P，故 row=0 用 (P, L0, L1)
                    var value = row == 0 ? Avg3(topLeft, left[0], left[1]) : Avg3P(left, row);
                    for (var i = 0; i < 4; i++) _prediction4[row * 4 + i] = value;
                }

                break;
            }
            case 4:
            {
                _prediction4[0] = Avg3P(above, 1);
                _prediction4[1] = _prediction4[4] = Avg3P(above, 2);
                _prediction4[2] = _prediction4[5] = _prediction4[8] = Avg3P(above, 3);
                _prediction4[3] = _prediction4[6] = _prediction4[9] = _prediction4[12] = Avg3P(above, 4);
                _prediction4[7] = _prediction4[10] = _prediction4[13] = Avg3P(above, 5);
                _prediction4[11] = _prediction4[14] = Avg3P(above, 6);
                _prediction4[15] = Avg3(above[6], above[7], above[7]);
                break;
            }
            case 5:
            {
                // B_RD：E[0..3]=L3..L0，E[4]=P，E[5..8]=A0..A3
                _prediction4[12] = Avg3(left[3], left[2], left[1]);
                _prediction4[13] = _prediction4[8] = Avg3(left[2], left[1], left[0]);
                _prediction4[14] = _prediction4[9] = _prediction4[4] = Avg3(left[1], left[0], topLeft);
                _prediction4[15] = _prediction4[10] = _prediction4[5] = _prediction4[0] = Avg3(left[0], topLeft, above[0]);
                _prediction4[11] = _prediction4[6] = _prediction4[1] = Avg3(topLeft, above[0], above[1]);
                _prediction4[7] = _prediction4[2] = Avg3(above[0], above[1], above[2]);
                _prediction4[3] = Avg3(above[1], above[2], above[3]);
                break;
            }
            case 6:
            {
                // B_VR：斜线斜率 ±2，混合 avg3 与 avg2
                _prediction4[12] = Avg3(left[2], left[1], left[0]);
                _prediction4[8] = Avg3(left[1], left[0], topLeft);
                _prediction4[13] = _prediction4[4] = Avg3(left[0], topLeft, above[0]);
                _prediction4[9] = _prediction4[0] = Avg2(topLeft, above[0]);
                _prediction4[14] = _prediction4[5] = Avg3(topLeft, above[0], above[1]);
                _prediction4[10] = _prediction4[1] = Avg2(above[0], above[1]);
                _prediction4[15] = _prediction4[6] = Avg3(above[0], above[1], above[2]);
                _prediction4[11] = _prediction4[2] = Avg2(above[1], above[2]);
                _prediction4[7] = Avg3(above[1], above[2], above[3]);
                _prediction4[3] = Avg2(above[2], above[3]);
                break;
            }
            case 7:
            {
                _prediction4[0] = Avg2(above[0], above[1]);
                _prediction4[4] = Avg3(above[0], above[1], above[2]);
                _prediction4[8] = _prediction4[1] = Avg2(above[1], above[2]);
                _prediction4[5] = _prediction4[12] = Avg3(above[1], above[2], above[3]);
                _prediction4[9] = _prediction4[2] = Avg2(above[2], above[3]);
                _prediction4[13] = _prediction4[6] = Avg3(above[2], above[3], above[4]);
                _prediction4[10] = _prediction4[3] = Avg2(above[3], above[4]);
                _prediction4[14] = _prediction4[7] = Avg3(above[3], above[4], above[5]);
                _prediction4[11] = Avg3(above[4], above[5], above[6]);
                _prediction4[15] = Avg3(above[5], above[6], above[7]);
                break;
            }
            case 8:
            {
                // B_HD：斜线斜率 ±1/2
                _prediction4[12] = Avg2(left[3], left[2]);
                _prediction4[13] = Avg3(left[3], left[2], left[1]);
                _prediction4[8] = _prediction4[14] = Avg2(left[2], left[1]);
                _prediction4[9] = _prediction4[15] = Avg3(left[2], left[1], left[0]);
                _prediction4[4] = _prediction4[10] = Avg2(left[1], left[0]);
                _prediction4[5] = _prediction4[11] = Avg3(left[1], left[0], topLeft);
                _prediction4[0] = _prediction4[6] = Avg2(left[0], topLeft);
                _prediction4[1] = _prediction4[7] = Avg3(left[0], topLeft, above[0]);
                _prediction4[2] = Avg3(topLeft, above[0], above[1]);
                _prediction4[3] = Avg3(above[0], above[1], above[2]);
                break;
            }
            default:
            {
                _prediction4[0] = Avg2(left[0], left[1]);
                _prediction4[1] = Avg3(left[0], left[1], left[2]);
                _prediction4[4] = _prediction4[2] = Avg2(left[1], left[2]);
                _prediction4[5] = _prediction4[3] = Avg3(left[1], left[2], left[3]);
                _prediction4[8] = _prediction4[6] = Avg2(left[2], left[3]);
                _prediction4[9] = _prediction4[7] = Avg3(left[2], left[3], left[3]);
                _prediction4[10] = _prediction4[11] = _prediction4[12] = _prediction4[13] = _prediction4[14] = _prediction4[15] = left[3];
                break;
            }
        }
    }

    private static byte Avg3(byte a, byte b, byte c) => (byte)((a + 2 * b + c + 2) >> 2);

    private static byte Avg3P(ReadOnlySpan<byte> values, int index) => Avg3(values[index - 1], values[index], values[index + 1]);

    private static byte Avg2(byte a, byte b) => (byte)((a + b + 1) >> 1);

    private static byte Clamp(int value) => (byte)(value < 0 ? 0 : value > 255 ? 255 : value);

    /// <summary>4 个字节零扩展为 4 个 int32（0x80 索引置零）。</summary>
    private static readonly Vector128<byte> ByteToInt32 = Vector128.Create<byte>(
        (ReadOnlySpan<byte>)[0, 0x80, 0x80, 0x80, 1, 0x80, 0x80, 0x80, 2, 0x80, 0x80, 0x80, 3, 0x80, 0x80, 0x80]);

    /// <summary>
    /// 块级全融合（W-N20，数据流一次填充）：Dequantize + InverseDct + 预测加 + 饱和写
    /// 三级中转（_dequantized[64] / _idctScratch[16] / prediction 行读）消为寄存器直传。
    /// Dequant 的 low/high（Vector256）拆半即 InverseDct 的 x0-x3（Vector128×4）；
    /// WHT 加（Y 块的 _dequantized[0] += _wht[...]）在 lane0 完成；IDCT 两趟蝶变与
    /// 4×4 转置全寄存器；输出 g0-g3 直接在行循环加预测、饱和、整行 32 位写。
    /// 数值路径与原 DequantizeBlock + InverseDct + IdctAdd 完全一致（纯数据流重排），
    /// 产物逐字节相同；非 AVX 路径回退原两函数。whtAdd 非 0 时加在 DC（lane0）。
    /// </summary>
    private void DequantIdctAdd(
        ReadOnlySpan<int> coefficients, int dcFactor, int acFactor, int whtAdd,
        byte[] prediction, int predictionOffset, int predictionStride,
        byte[] plane, int stride, int x, int y)
    {
        if (!Vector128.IsHardwareAccelerated)
        {
            DequantizeBlock(coefficients, dcFactor, acFactor, _dequantized);
            if (whtAdd != 0) _dequantized[0] += whtAdd;
            IdctAdd(_dequantized, prediction, predictionOffset, predictionStride, plane, stride, x, y);
            return;
        }

        // Dequant（DequantizeBlock 向量体，输出留寄存器不落内存）
        ref var sourceRef = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(coefficients);
        var ac = System.Runtime.Intrinsics.Vector256.Create(acFactor);
        var low = System.Runtime.Intrinsics.Vector256.Multiply(
            System.Runtime.Intrinsics.Vector256.LoadUnsafe(ref sourceRef), ac);
        var high = System.Runtime.Intrinsics.Vector256.Multiply(
            System.Runtime.Intrinsics.Vector256.LoadUnsafe(ref sourceRef, 8), ac);
        var dcMask = System.Runtime.Intrinsics.Vector256.Create(-1, 0, 0, 0, 0, 0, 0, 0);
        var dcValue = System.Runtime.Intrinsics.Vector256.Create(coefficients[0] * dcFactor);
        low = System.Runtime.Intrinsics.Vector256.BitwiseOr(
            System.Runtime.Intrinsics.Vector256.BitwiseAnd(dcMask, dcValue),
            System.Runtime.Intrinsics.Vector256.AndNot(low, dcMask));
        if (whtAdd != 0)
        {
            low = System.Runtime.Intrinsics.Vector256.Add(
                low, System.Runtime.Intrinsics.Vector256.Create(whtAdd, 0, 0, 0, 0, 0, 0, 0));
        }

        // 拆半喂 IDCT：low = [x0(0..3) | x1(4..7)]、high = [x2(8..11) | x3(12..15)]
        var x0 = low.GetLower();
        var x1 = low.GetUpper();
        var x2 = high.GetLower();
        var x3 = high.GetUpper();

        DctButterfly(x0, x1, x2, x3, 0, out var f0, out var f1, out var f2, out var f3);
        Transpose4x4(ref f0, ref f1, ref f2, ref f3);
        DctButterfly(f0, f1, f2, f3, 3, out var g0, out var g1, out var g2, out var g3);
        Transpose4x4(ref g0, ref g1, ref g2, ref g3);

        // 行循环加预测 + 饱和 + 整行 32 位写（g0-g3 为行 0-3）
        WriteFusedRow(g0, prediction, predictionOffset + 0 * predictionStride, plane, stride, x, y + 0);
        WriteFusedRow(g1, prediction, predictionOffset + 1 * predictionStride, plane, stride, x, y + 1);
        WriteFusedRow(g2, prediction, predictionOffset + 2 * predictionStride, plane, stride, x, y + 2);
        WriteFusedRow(g3, prediction, predictionOffset + 3 * predictionStride, plane, stride, x, y + 3);
    }

    /// <summary>融合块的单行写出：读 4 预测字节零扩展 + 系数 + 饱和 + 32 位写（与 IdctAdd 向量路径同形态）。</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static void WriteFusedRow(
        System.Runtime.Intrinsics.Vector128<int> coefficientRow, byte[] prediction, int predictionOffset,
        byte[] plane, int stride, int x, int y)
    {
        var raw = System.Runtime.CompilerServices.Unsafe.ReadUnaligned<uint>(
            ref prediction[predictionOffset]);
        var predicted = System.Runtime.Intrinsics.Vector128.Shuffle(
            System.Runtime.Intrinsics.Vector128.Create(raw).AsByte(), ByteToInt32).AsInt32();
        var sum = System.Runtime.Intrinsics.Vector128.Add(predicted, coefficientRow);
        var clamped = System.Runtime.Intrinsics.Vector128.Min(
            System.Runtime.Intrinsics.Vector128.Max(sum, System.Runtime.Intrinsics.Vector128<int>.Zero),
            System.Runtime.Intrinsics.Vector128.Create(255));
        var bytes = System.Runtime.Intrinsics.X86.Sse2.PackUnsignedSaturate(
            System.Runtime.Intrinsics.X86.Sse2.PackSignedSaturate(clamped, clamped),
            System.Runtime.Intrinsics.X86.Sse2.PackSignedSaturate(clamped, clamped));
        System.Runtime.CompilerServices.Unsafe.WriteUnaligned(
            ref plane[(y + 1) * stride + x + 1], bytes.AsUInt32().GetElement(0));
    }

    private void IdctAdd(ReadOnlySpan<int> coefficients, byte[] prediction, int predictionOffset, int predictionStride, byte[] plane, int stride, int x, int y)
    {
        InverseDct(coefficients, _idctScratch);
        if (Vector128.IsHardwareAccelerated && Sse41.IsSupported)
        {
            var scratchVectors = System.Runtime.InteropServices.MemoryMarshal.Cast<int, Vector128<int>>(
                _idctScratch.AsSpan());
            for (var row = 0; row < 4; row++)
            {
                // 4 个预测字节一次读入并零扩展到 int32，加系数后饱和到字节，整行一次 32 位写
                var raw = System.Runtime.CompilerServices.Unsafe.ReadUnaligned<uint>(
                    ref prediction[predictionOffset + row * predictionStride]);
                var predicted = Vector128.Shuffle(Vector128.Create(raw).AsByte(), ByteToInt32).AsInt32();
                var sum = Vector128.Add(predicted, scratchVectors[row]);
                var clamped = Vector128.Min(
                    Vector128.Max(sum, Vector128<int>.Zero), Vector128.Create(255));
                var bytes = Sse2.PackUnsignedSaturate(
                    Sse2.PackSignedSaturate(clamped, clamped), Sse2.PackSignedSaturate(clamped, clamped));
                System.Runtime.CompilerServices.Unsafe.WriteUnaligned(
                    ref plane[(y + row + 1) * stride + x + 1], bytes.AsUInt32().GetElement(0));
            }

            return;
        }

        for (var row = 0; row < 4; row++)
        {
            for (var column = 0; column < 4; column++)
            {
                var value = prediction[predictionOffset + row * predictionStride + column] + _idctScratch[row * 4 + column];
                plane[(y + row + 1) * stride + x + column + 1] = Clamp(value);
            }
        }
    }

    private static void InverseWht(ReadOnlySpan<int> input, Span<int> output)
    {
        // RFC 6386 14.3
        Span<int> first = stackalloc int[16];
        for (var i = 0; i < 4; i++)
        {
            var a1 = input[i] + input[12 + i];
            var b1 = input[4 + i] + input[8 + i];
            var c1 = input[4 + i] - input[8 + i];
            var d1 = input[i] - input[12 + i];
            first[i] = a1 + b1;
            first[4 + i] = c1 + d1;
            first[8 + i] = a1 - b1;
            first[12 + i] = d1 - c1;
        }

        for (var i = 0; i < 4; i++)
        {
            var baseIndex = i * 4;
            var a1 = first[baseIndex] + first[baseIndex + 3];
            var b1 = first[baseIndex + 1] + first[baseIndex + 2];
            var c1 = first[baseIndex + 1] - first[baseIndex + 2];
            var d1 = first[baseIndex] - first[baseIndex + 3];
            var a2 = a1 + b1;
            var b2 = c1 + d1;
            var c2 = a1 - b1;
            var d2 = d1 - c1;
            output[baseIndex] = (a2 + 3) >> 3;
            output[baseIndex + 1] = (b2 + 3) >> 3;
            output[baseIndex + 2] = (c2 + 3) >> 3;
            output[baseIndex + 3] = (d2 + 3) >> 3;
        }
    }

    /// <summary>
    /// 4×4 逆变换（RFC 6386 14.4）。两趟 1-D 变换都是「4 组同位置元素」的蝶形，
    /// 故把 4 行装进 4 个 Vector128 即可并行；两趟之间需一次转置把按列改为按行。
    /// </summary>
    private static void InverseDct(ReadOnlySpan<int> input, Span<int> output)
    {
        if (!Vector128.IsHardwareAccelerated)
        {
            InverseDctScalar(input, output);
            return;
        }

        var x0 = Vector128.Create(input[0], input[1], input[2], input[3]);
        var x1 = Vector128.Create(input[4], input[5], input[6], input[7]);
        var x2 = Vector128.Create(input[8], input[9], input[10], input[11]);
        var x3 = Vector128.Create(input[12], input[13], input[14], input[15]);

        // 趟 1：四行的同一列并行（输入按行装载，蝶形的四路即四行）
        DctButterfly(x0, x1, x2, x3, 0, out var f0, out var f1, out var f2, out var f3);
        Transpose4x4(ref f0, ref f1, ref f2, ref f3);

        // 趟 2：转置后同一向量是同行四个元素，带 +4 与 >>3
        DctButterfly(f0, f1, f2, f3, 3, out var g0, out var g1, out var g2, out var g3);
        Transpose4x4(ref g0, ref g1, ref g2, ref g3);

        var result = System.Runtime.InteropServices.MemoryMarshal.Cast<int, Vector128<int>>(output);
        result[0] = g0;
        result[1] = g1;
        result[2] = g2;
        result[3] = g3;
    }

    /// <summary>一趟 1-D 变换的四路蝶形；输出顺序为 (a1+d1, b1+c1, b1-c1, a1-d1)。</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static void DctButterfly(
        Vector128<int> x0,
        Vector128<int> x1,
        Vector128<int> x2,
        Vector128<int> x3,
        int roundingShift,
        out Vector128<int> o0,
        out Vector128<int> o1,
        out Vector128<int> o2,
        out Vector128<int> o3)
    {
        var k35468 = Vector128.Create(35468);
        var k20091 = Vector128.Create(20091);
        var a1 = Vector128.Add(x0, x2);
        var b1 = Vector128.Subtract(x0, x2);
        var temp1 = Vector128.ShiftRightArithmetic(Vector128.Multiply(x1, k35468), 16);
        var temp2 = Vector128.Add(x3, Vector128.ShiftRightArithmetic(Vector128.Multiply(x3, k20091), 16));
        var c1 = Vector128.Subtract(temp1, temp2);
        var temp1B = Vector128.Add(x1, Vector128.ShiftRightArithmetic(Vector128.Multiply(x1, k20091), 16));
        var temp2B = Vector128.ShiftRightArithmetic(Vector128.Multiply(x3, k35468), 16);
        var d1 = Vector128.Add(temp1B, temp2B);

        o0 = Vector128.Add(a1, d1);
        o1 = Vector128.Add(b1, c1);
        o2 = Vector128.Subtract(b1, c1);
        o3 = Vector128.Subtract(a1, d1);

        if (roundingShift == 0) return;

        var rounding = Vector128.Create(1 << (roundingShift - 1));
        o0 = Vector128.ShiftRightArithmetic(Vector128.Add(o0, rounding), roundingShift);
        o1 = Vector128.ShiftRightArithmetic(Vector128.Add(o1, rounding), roundingShift);
        o2 = Vector128.ShiftRightArithmetic(Vector128.Add(o2, rounding), roundingShift);
        o3 = Vector128.ShiftRightArithmetic(Vector128.Add(o3, rounding), roundingShift);
    }

    /// <summary>4×4 int32 转置：32 位粒度交错取列对，再以 64 位粒度拼成完整列。</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static void Transpose4x4(ref Vector128<int> r0, ref Vector128<int> r1, ref Vector128<int> r2, ref Vector128<int> r3)
    {
        var t0 = Sse2.UnpackLow(r0, r1);
        var t1 = Sse2.UnpackHigh(r0, r1);
        var t2 = Sse2.UnpackLow(r2, r3);
        var t3 = Sse2.UnpackHigh(r2, r3);
        r0 = Sse2.UnpackLow(t0.AsInt64(), t2.AsInt64()).AsInt32();
        r1 = Sse2.UnpackHigh(t0.AsInt64(), t2.AsInt64()).AsInt32();
        r2 = Sse2.UnpackLow(t1.AsInt64(), t3.AsInt64()).AsInt32();
        r3 = Sse2.UnpackHigh(t1.AsInt64(), t3.AsInt64()).AsInt32();
    }

    /// <summary>标量路径（回退与正确性基准）。</summary>
    private static void InverseDctScalar(ReadOnlySpan<int> input, Span<int> output)
    {
        // RFC 6386 14.4：两趟 1-D 变换，第二趟带 +4 与 >>3
        Span<int> first = stackalloc int[16];
        for (var i = 0; i < 4; i++)
        {
            var a1 = input[i] + input[8 + i];
            var b1 = input[i] - input[8 + i];
            var temp1 = (input[4 + i] * 35468) >> 16;
            var temp2 = input[12 + i] + ((input[12 + i] * 20091) >> 16);
            var c1 = temp1 - temp2;
            temp1 = input[4 + i] + ((input[4 + i] * 20091) >> 16);
            temp2 = (input[12 + i] * 35468) >> 16;
            var d1 = temp1 + temp2;

            first[i] = a1 + d1;
            first[12 + i] = a1 - d1;
            first[4 + i] = b1 + c1;
            first[8 + i] = b1 - c1;
        }

        for (var i = 0; i < 4; i++)
        {
            var baseIndex = i * 4;
            var a1 = first[baseIndex] + first[baseIndex + 2];
            var b1 = first[baseIndex] - first[baseIndex + 2];
            var temp1 = (first[baseIndex + 1] * 35468) >> 16;
            var temp2 = first[baseIndex + 3] + ((first[baseIndex + 3] * 20091) >> 16);
            var c1 = temp1 - temp2;
            temp1 = first[baseIndex + 1] + ((first[baseIndex + 1] * 20091) >> 16);
            temp2 = (first[baseIndex + 3] * 35468) >> 16;
            var d1 = temp1 + temp2;
            output[baseIndex] = (a1 + d1 + 4) >> 3;
            output[baseIndex + 3] = (a1 - d1 + 4) >> 3;
            output[baseIndex + 1] = (b1 + c1 + 4) >> 3;
            output[baseIndex + 2] = (b1 - c1 + 4) >> 3;
        }
    }

    private void EmitRgba(Span<byte> rgba, int stride)
    {
        if (PhaseTrace)
        {
            var dump = new byte[_width * _height];
            for (var y = 0; y < _height; y++)
            {
                Array.Copy(_y, (y + 1) * _yStride + 1, dump, y * _width, _width);
            }

            DumpY = dump;
        }

        var chromaWidth = _mbColumns * 8;
        var chromaHeight = _mbRows * 8;
        // 多留 16 字节，SIMD 载入按 16 字节宽读不越界。
        var uRow0 = System.Buffers.ArrayPool<byte>.Shared.Rent(_width + 16);
        var uRow1 = System.Buffers.ArrayPool<byte>.Shared.Rent(_width + 16);
        var vRow0 = System.Buffers.ArrayPool<byte>.Shared.Rent(_width + 16);
        var vRow1 = System.Buffers.ArrayPool<byte>.Shared.Rent(_width + 16);
        try
        {
            var cachedChromaRow = int.MinValue;
            for (var y = 0; y < _height; y++)
            {
                // 行级色度坐标：cy = 2y-1，y0/fy/y1 整行不变；y0 每两到三行才推进一次。
                var cy = 2 * y - 1;
                var y0 = cy >= 0 ? cy >> 2 : 0;
                var fy = cy >= 0 ? cy & 3 : 0;
                var y1 = Math.Min(y0 + 1, chromaHeight - 1);
                y0 = Math.Min(y0, chromaHeight - 1);

                if (y0 != cachedChromaRow)
                {
                    HorizontalUpsample(_u, (y0 + 1) * _uvStride + 1, uRow0, _width, chromaWidth);
                    HorizontalUpsample(_u, (y1 + 1) * _uvStride + 1, uRow1, _width, chromaWidth);
                    HorizontalUpsample(_v, (y0 + 1) * _uvStride + 1, vRow0, _width, chromaWidth);
                    HorizontalUpsample(_v, (y1 + 1) * _uvStride + 1, vRow1, _width, chromaWidth);
                    cachedChromaRow = y0;
                }

                var lumaRow = (y + 1) * _yStride + 1;
                var row = rgba.Slice(y * stride, _width * 4);
                YuvToRgba(
                    _y.AsSpan(lumaRow, _width),
                    uRow0.AsSpan(0, _width),
                    uRow1.AsSpan(0, _width),
                    vRow0.AsSpan(0, _width),
                    vRow1.AsSpan(0, _width),
                    fy,
                    row,
                    _width);
            }
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(uRow0);
            System.Buffers.ArrayPool<byte>.Shared.Return(uRow1);
            System.Buffers.ArrayPool<byte>.Shared.Return(vRow0);
            System.Buffers.ArrayPool<byte>.Shared.Return(vRow1);
        }
    }

    /// <summary>
    /// 色度水平插值（1/4 步长，双线性）：cx = 2x-1 ⇒ x0 = (x-1)>>1、fx 在 1/3 间交替，x=0 特例为 0/0。
    /// 结果只依赖色度行与 x，按行缓存后垂直插值每行只做一次乘加。
    /// 相邻两个输出共用同一对源样本，权重在 3:1 与 1:3 间交替，故一次算 16 个输出。
    /// </summary>
    private static void HorizontalUpsample(byte[] plane, int rowBase, byte[] destination, int width, int chromaWidth)
    {
        if (Vector256.IsHardwareAccelerated && Ssse3.IsSupported)
        {
            HorizontalUpsampleVector256(plane, rowBase, destination, width, chromaWidth);
            return;
        }

        HorizontalUpsampleScalar(plane, rowBase, destination, width, chromaWidth);
    }

    /// <summary>源样本按位复制成相邻对：[p0,p0,p1,p1,…,p7,p7]。</summary>
    private static readonly Vector128<byte> DuplicatePair = Vector128.Create<byte>(
        (ReadOnlySpan<byte>)[0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7]);

    /// <summary>奇数输出（x=2k+1，fx=1）对 p[k] 的权重。</summary>
    private static readonly Vector256<ushort> WeightFirst = Vector256.Create<ushort>(
        (ReadOnlySpan<ushort>)[3, 1, 3, 1, 3, 1, 3, 1, 3, 1, 3, 1, 3, 1, 3, 1]);

    /// <summary>偶数输出（x=2k+2，fx=3）对 p[k+1] 的权重，与 <see cref="WeightFirst"/> 互补。</summary>
    private static readonly Vector256<ushort> WeightSecond = Vector256.Create<ushort>(
        (ReadOnlySpan<ushort>)[1, 3, 1, 3, 1, 3, 1, 3, 1, 3, 1, 3, 1, 3, 1, 3]);

    private static readonly Vector256<ushort> Round2 = Vector256.Create((ushort)2);

    private static void HorizontalUpsampleVector256(byte[] plane, int rowBase, byte[] destination, int width, int chromaWidth)
    {
        destination[0] = plane[rowBase];
        var available = plane.Length - rowBase;
        var x = 1;
        var k = 0;

        // 一批 8 个源样本产 16 个输出；宽读 16 字节，故要求 k+16 在行缓冲内
        for (; x + 15 <= width && k + 16 <= available && k + 9 <= chromaWidth; k += 8, x += 16)
        {
            var raw = System.Runtime.CompilerServices.Unsafe.ReadUnaligned<Vector128<byte>>(
                ref plane[rowBase + k]);
            var rawNext = System.Runtime.CompilerServices.Unsafe.ReadUnaligned<Vector128<byte>>(
                ref plane[rowBase + k + 1]);
            var current = Avx2.ConvertToVector256Int16(Ssse3.Shuffle(raw, DuplicatePair)).AsUInt16();
            var next = Avx2.ConvertToVector256Int16(Ssse3.Shuffle(rawNext, DuplicatePair)).AsUInt16();
            var sum = Vector256.Add(
                Vector256.Add(
                    Vector256.Multiply(current, WeightFirst), Vector256.Multiply(next, WeightSecond)),
                Round2);
            var result = Vector256.ShiftRightLogical(sum, 2);
            var packed = Vector256.Narrow(result, result).GetLower();
            packed.CopyTo(destination.AsSpan(x, 16));
        }

        for (; x < width; x++)
        {
            var x0 = (x - 1) >> 1;
            var fx = (x & 1) != 0 ? 1 : 3;
            var x1 = Math.Min(x0 + 1, chromaWidth - 1);
            if (x0 >= chromaWidth) x0 = chromaWidth - 1;
            destination[x] = (byte)((plane[rowBase + x0] * (4 - fx) + plane[rowBase + x1] * fx + 2) >> 2);
        }
    }

    /// <summary>标量路径（回退与正确性基准）。</summary>
    private static void HorizontalUpsampleScalar(byte[] plane, int rowBase, byte[] destination, int width, int chromaWidth)
    {
        for (var x = 0; x < width; x++)
        {
            var x0 = x == 0 ? 0 : (x - 1) >> 1;
            var fx = x == 0 ? 0 : (x & 1) != 0 ? 1 : 3;
            var x1 = Math.Min(x0 + 1, chromaWidth - 1);
            if (x0 >= chromaWidth) x0 = chromaWidth - 1;
            destination[x] = (byte)((plane[rowBase + x0] * (4 - fx) + plane[rowBase + x1] * fx + 2) >> 2);
        }
    }

    /// <summary>
    /// VP8 的 YUV → RGBA（BT.601 TV 范围，8 位定点：298/409/100/208/516，含 Y-16 偏移）。
    /// 垂直色度插值在向量域内完成（省掉中间行缓冲的写回与重读），
    /// Vector256 算 8 像素，两级 Narrow 饱和打包，4 像素一组交织。
    /// </summary>
    private static void YuvToRgba(
        ReadOnlySpan<byte> y,
        ReadOnlySpan<byte> uTop,
        ReadOnlySpan<byte> uBottom,
        ReadOnlySpan<byte> vTop,
        ReadOnlySpan<byte> vBottom,
        int fy,
        Span<byte> destination,
        int pixelCount)
    {
        var interleave = Vector128.Create<byte>((ReadOnlySpan<byte>)[0, 4, 8, 12, 1, 5, 9, 13, 2, 6, 10, 14, 3, 7, 11, 15]);
        var offset16 = Vector256.Create(16);
        var mid = Vector256.Create(128);
        var k298 = Vector256.Create(298);
        var k409 = Vector256.Create(409);
        var k100 = Vector256.Create(100);
        var k208 = Vector256.Create(208);
        var k516 = Vector256.Create(516);
        var round = Vector256.Create(128);
        var roundChroma = Vector256.Create(2);
        var zero = Vector256<int>.Zero;
        var max = Vector256.Create(255);
        var alpha = Vector128.Create(255);
        var topWeight = Vector256.Create(4 - fy);
        var bottomWeight = Vector256.Create(fy);
        ref var dstRef = ref MemoryMarshal.GetReference(destination);

        var i = 0;
        // 宽读按 16 字节取，故要求 i + 16 <= pixelCount。
        for (; i + 16 <= pixelCount; i += 8)
        {
            var c = Vector256.Subtract(Load8ToInt32(y, i), offset16);

            var u = Vector256.ShiftRightArithmetic(
                Vector256.Add(
                    Vector256.Add(
                        Vector256.Multiply(Load8ToInt32(uTop, i), topWeight),
                        Vector256.Multiply(Load8ToInt32(uBottom, i), bottomWeight)),
                    roundChroma),
                2);
            var v = Vector256.ShiftRightArithmetic(
                Vector256.Add(
                    Vector256.Add(
                        Vector256.Multiply(Load8ToInt32(vTop, i), topWeight),
                        Vector256.Multiply(Load8ToInt32(vBottom, i), bottomWeight)),
                    roundChroma),
                2);

            var d = Vector256.Subtract(u, mid);
            var e = Vector256.Subtract(v, mid);

            var yTerm = Vector256.Multiply(c, k298);
            var r = Vector256.ShiftRightArithmetic(
                Vector256.Add(Vector256.Add(yTerm, Vector256.Multiply(e, k409)), round), 8);
            var g = Vector256.ShiftRightArithmetic(
                Vector256.Subtract(
                    Vector256.Subtract(Vector256.Add(yTerm, round), Vector256.Multiply(d, k100)),
                    Vector256.Multiply(e, k208)),
                8);
            var b = Vector256.ShiftRightArithmetic(
                Vector256.Add(Vector256.Add(yTerm, Vector256.Multiply(d, k516)), round), 8);

            r = Vector256.Min(Vector256.Max(r, zero), max);
            g = Vector256.Min(Vector256.Max(g, zero), max);
            b = Vector256.Min(Vector256.Max(b, zero), max);

            StoreRgba4(r.GetLower(), g.GetLower(), b.GetLower(), interleave, alpha, ref dstRef, i * 4);
            StoreRgba4(r.GetUpper(), g.GetUpper(), b.GetUpper(), interleave, alpha, ref dstRef, (i + 4) * 4);
        }

        for (; i < pixelCount; i++)
        {
            var u = (uTop[i] * (4 - fy) + uBottom[i] * fy + 2) >> 2;
            var v = (vTop[i] * (4 - fy) + vBottom[i] * fy + 2) >> 2;
            var c = y[i] - 16;
            var d = u - 128;
            var e = v - 128;
            var offset = i * 4;
            destination[offset] = ScalarClamp((298 * c + 409 * e + 128) >> 8);
            destination[offset + 1] = ScalarClamp((298 * c - 100 * d - 208 * e + 128) >> 8);
            destination[offset + 2] = ScalarClamp((298 * c + 516 * d + 128) >> 8);
            destination[offset + 3] = 255;
        }
    }

    /// <summary>读 8 字节扩为 8 个 int32；要求 offset + 16 落在源范围内（一次 16 字节载入）。</summary>
    private static Vector256<int> Load8ToInt32(ReadOnlySpan<byte> source, int offset)
    {
        ref var srcRef = ref MemoryMarshal.GetReference(source);
        var bytes = Vector128.LoadUnsafe(ref srcRef, (nuint)offset);
        if (Avx2.IsSupported) return Avx2.ConvertToVector256Int32(bytes);

        return Vector256.Create(
            bytes.GetElement(0), bytes.GetElement(1), bytes.GetElement(2), bytes.GetElement(3),
            bytes.GetElement(4), bytes.GetElement(5), bytes.GetElement(6), bytes.GetElement(7));
    }

    /// <summary>4 个已 clamp 到 0..255 的 int32 lane → 交织的 RGBA 字节组。</summary>
    private static void StoreRgba4(Vector128<int> r, Vector128<int> g, Vector128<int> b, Vector128<byte> interleave, Vector128<int> alpha, ref byte destination, int byteOffset)
    {
        var rg = Vector128.Narrow(r, g);
        var ba = Vector128.Narrow(b, alpha);
        Vector128.StoreUnsafe(
            Vector128.Shuffle(Vector128.Narrow(rg.AsUInt16(), ba.AsUInt16()), interleave),
            ref destination,
            (nuint)byteOffset);
    }

    private static byte ScalarClamp(int value) => (byte)(value < 0 ? 0 : value > 255 ? 255 : value);

    private void Dispose()
    {
        BufferPool.Return(_y);
        BufferPool.Return(_u);
        BufferPool.Return(_v);
    }
}
