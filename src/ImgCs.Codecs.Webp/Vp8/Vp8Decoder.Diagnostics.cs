// VP8 解码的诊断状态与开关：段归因、概率直方图、快照导出与 A/B 开关。
namespace ImgCs.Codecs.Webp.Vp8;

internal sealed partial class Vp8Decoder
{
    /// <summary>诊断：B_PRED 的 16 个子模式直方图（PhaseTrace 时填充，测真实流的模式分布）。</summary>
    internal static readonly int[] BModeHistogram = new int[10];

    /// <summary>诊断：段归因（诊断用）：宏块头 / 系数解码与逆变换 / 重建 / YUV 输出。按线程隔离。</summary>
    [ThreadStatic] internal static (double HeaderMs, double CoeffMs, double ReconstructMs, double EmitMs) LastPhaseMs;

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
    /// 环路滤波实现（RFC 6386 第 15 节），当前不接入解码主流程。
    /// 短边部分宏块可能越界；在 1920×1080 上只改动 4.1% 的像素且耗时不降。
    /// 边界处理修复后再评估是否默认开启。
    /// </summary>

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
}
