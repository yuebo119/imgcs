// WebP 无损解码（VP8L 规范）：LSB 位流、规范前缀码、LZ77 + 颜色缓存、四种逆变换。
// 按职责分片：本文件承载诊断状态、主入口与头部解析；ALPH 通道解码、熵段主循环、
// 三种逆变换、颜色索引展开分别在 .Alpha.cs / .Entropy.cs / .Transforms.cs / .Predictor.cs / .ColorIndex.cs。
using System.Buffers;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using ImgCs.Primitives.Memory;
using ImgCs.Core.Pixels;

namespace ImgCs.Codecs.Webp;

internal static partial class Vp8lDecoder
{
    internal static bool Trace;
    internal static readonly List<string> Log = [];

    /// <summary>段归因（诊断用）：主图熵解码与像素拷贝 / 逆变换。按线程隔离。</summary>
    [ThreadStatic] internal static (double EntropyMs, double InverseMs) LastPhaseMs;

    /// <summary>
    /// 诊断开关：把主图熵段拆成 Huffman 符号读取 / LZ77 拷贝 / 其余三段累计。
    /// 生产恒为 false（零默认路径开销），仅供 <c>--kernel webp-ll-entropy-split</c> 归因跑一次。
    /// 存在理由：熵段占 WebP-lossless dec 78%（PhotoLike 判定语料），第 57 轮只优化了其中的
    /// LZ77 复制子段（UiLow 1.17×），符号读取与拷贝的当前权重未经拆分验证；与 JPEG 熵段
    /// （BL-76）、GIF LZW 段（BL-75）、VP8 布尔熵段（BL-79）的子段拆分同形态。
    /// </summary>
    internal static bool ProfileEntropySplit;

    /// <summary>熵段三子段累计（仅 <see cref="ProfileEntropySplit"/> 为 true 时填充）。</summary>
    internal static (double SymbolMs, double CopyMs, double RestMs) LastEntropySplit;

    /// <summary>插针态：主循环 InsertCache（颜色缓存写入）累计 ms（仅 <see cref="ProfileEntropySplit"/> 为 true 时填充）。</summary>
    internal static double EntropyInsertCacheMs;

    /// <summary>
    /// 诊断开关：把熵段里「循环外」部分（颜色缓存分配 / 熵图像子图 / 码表组构建）再拆成
    /// 缓存 / 子图 / 码长读取 / 表构建四段，并统计 Build 调用次数与 meta 组使用数。
    /// 生产恒为 false（零默认路径开销），仅供 <c>--kernel webp-ll-meta-split</c> 归因跑一次。
    /// 存在理由：BL-80 记录熵段 45% 在循环外（meta 熵图像子图解码 + 码表构建）但未做子段拆分，
    /// 码表构建的 symbols 排序（15×256 双层遍历）与快表填充（256 次 DecodeUpTo8）是固定成本主体，
    /// 组数多时值得验证其权重后再决定是否优化。
    /// </summary>
    internal static bool ProfileMetaSplit;

    /// <summary>循环外四段累计 ms（仅 <see cref="ProfileMetaSplit"/> 为 true 时填充；GroupMs 含 BuildMs，纯码长读取 = GroupMs − BuildMs）。</summary>
    internal static double MetaCacheMs, MetaSubMs, MetaGroupMs, MetaBuildMs;

    /// <summary>循环外计数（仅 <see cref="ProfileMetaSplit"/> 为 true 时填充）。</summary>
    internal static int MetaBuildCalls, MetaGroupsRead, MetaMaxCode;

    /// <summary>插针态：标记主循环实际使用过的 meta 组（解码后由 <see cref="CountUsedMetaGroups"/> 统计）。</summary>
    private static bool[]? _usedGroups;

    /// <summary>插针态：m12 逆预测的 clamp 触发统计（PhaseTrace 门控；前缀和路线的前提是触发率 ≈ 0）。</summary>
    internal static long M12Total, M12ClampHits;

    /// <summary>
    /// 生产开关：false 时 m12 退回通用逐像素路径（A/B 对照用）。
    /// 2026-11-28 第七十三轮接入：PhotoLike 判定流同进程交替 24 轮末 6 轮中位两次复测，
    /// 预测段 19.87/19.89 → 9.83/9.81 ms（2.02×）、整链 21.79/21.66 → 17.57/16.87 ms（1.24-1.28×），
    /// 五语料产物逐字节一致；其余语料非 m12 流不触发该路径（Gradient/WhiteNoise 整链噪声内）。
    /// </summary>
    internal static bool M12PrefixEnabled = true;

    /// <summary>诊断（PhaseTrace）：m12 前缀和批总数。</summary>
    internal static long M12Batches;

    // m12 前缀和的 pshufb 控制向量（字节索引从 dst 字节 0 起，bit7 = 清零）。
    // shift1/shift2 为「左移 1/2 像素」（dst[j] = src[j-4] / src[j-8]，低位补零），
    // 前缀和与 topShifted（取左上邻）共用；bcast 为 carry 的 4 字节广播；
    // shiftRight 为 xExt 的「右移 1 像素插 carry」（dst[j] = src[j-4] 后低 4 字节换 carry）。
    private static readonly Vector128<byte> M12Shift1Ctrl = Vector128.Create(
        (byte)0x80, 0x80, 0x80, 0x80, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11);
    private static readonly Vector128<byte> M12Shift2Ctrl = Vector128.Create(
        (byte)0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0, 1, 2, 3, 4, 5, 6, 7);
    private static readonly Vector128<byte> M12BcastCtrl = Vector128.Create(
        (byte)0, 1, 2, 3, 0, 1, 2, 3, 0, 1, 2, 3, 0, 1, 2, 3);
    private static readonly Vector128<byte> M12ShiftRightCtrl = Vector128.Create(
        (byte)0x80, 0x80, 0x80, 0x80, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11);
    /// <summary>像素 0（低 4 字节）掩码：混合界外值与 shuffle 结果用。</summary>
    private static readonly Vector128<byte> M12Pixel0Mask = Vector128.Create(
        (byte)0xFF, 0xFF, 0xFF, 0xFF, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
    private static readonly Vector128<short> M12Max255 = Vector128.Create((short)255);
    private static readonly Vector128<short> M12Zero = Vector128.Create((short)0);

    /// <summary>byte 向量零扩展到 short（重建值域 [0,255]，零扩展即真值）。</summary>
    private static Vector128<short> M12ZeroExtendWiden(Vector128<byte> value, bool lower)
    {
        var w = lower ? Vector128.WidenLower(value) : Vector128.WidenUpper(value);
        return System.Runtime.CompilerServices.Unsafe.As<Vector128<ushort>, Vector128<short>>(ref w);
    }

    /// <summary>清零循环外插针统计（探针每次归因跑一次前调用）。</summary>
    internal static void ResetMetaProfile()
    {
        MetaCacheMs = MetaSubMs = MetaGroupMs = MetaBuildMs = 0;
        MetaBuildCalls = MetaGroupsRead = MetaMaxCode = 0;
        _usedGroups = null;
    }

    /// <summary>插针态：统计主循环实际使用过的 meta 组数。</summary>
    internal static int CountUsedMetaGroups()
    {
        if (_usedGroups is null) return 0;
        var n = 0;
        for (var i = 0; i < _usedGroups.Length; i++)
        {
            if (_usedGroups[i]) n++;
        }
        return n;
    }

    /// <summary>诊断：把计时戳差转成 ms（仅插针开关为 true 时调用）。</summary>
    internal static double EntropyTick(long start) => (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;

    /// <summary>诊断开关：false 时逆色彩变换退回逐像素标量，用于同进程交替对照。</summary>
    internal static bool ColorSimdEnabled = true;

    /// <summary>诊断开关：false 时减绿逆变换退回纯标量（T-F18 A/B 对照用）。</summary>
    internal static bool SubtractGreenSimdEnabled = true;

    /// <summary>诊断开关：false 时 m2（上邻预测）退回逐像素，用于同进程交替对照。</summary>
    internal static bool M2VectorEnabled = true;

    /// <summary>诊断：逆变换各段的累计耗时（PhaseTrace 下累加，下一次解码前由调用方清零）。</summary>
    internal static double LastPredictorMs;

    /// <summary>诊断：工作区尺寸与变换链结束时的行宽（核对段耗时与像素数是否自洽）。</summary>
    internal static (int WorkWidth, int WorkHeight, int FinalWidth) LastDims;

    /// <summary>诊断：m1 前缀和路径实际处理的像素数（0 表示条件未命中）。</summary>

    internal static double LastColorTransformMs;

    internal static double LastSubtractGreenMs;

    internal static double LastOtherTransformMs;


    /// <summary>诊断：主循环的符号计数（literal 分量 / 复制 / 缓存命中）。</summary>
    internal static (long Green, long OtherComponents, long CopyPixels, long CacheHits) SymbolCounts;

    /// <summary>诊断：LZ77 复制的形态分布。NonOverlap = distance ≥ length（可用批量拷贝），
    /// Overlap = distance &lt; length（源与目标重叠，必须逐像素前推），CopyOps = 复制操作数。</summary>
    internal static (long CopyOps, long NonOverlapPixels, long OverlapPixels) CopyShape;

    /// <summary>诊断：copy 路径的 distance 累计与 color cache 大小（仅 PhaseTrace 下写，用于 LZ77 批量候选取证）。</summary>
    internal static long CopyTotalDistance;
    internal static int LastCacheSize;

    /// <summary>诊断：LZ77 拷贝长度直方图（PhaseTrace 门控）：桶 0-7 = 长度 1-8，桶 8-15 = 9-16…桶 24 = ≥64。
    /// 用于量「Vector256 8 像素批以下」的拷贝占比（小 chunk 走标量尾）。</summary>
    internal static readonly long[] CopyLengthHistogram = new long[25];
    internal static int CopyHistogramMaxLength = 1024;

    internal enum Vp8lDecodeError
    {
        None,
        DestinationTooSmall,
        InvalidData,
    }

    [ThreadStatic]
    internal static Vp8lDecodeError Error;

    /// <summary>诊断开关：统计逆预测的 mode 分布（[0] 存 modeCount，[1..14] 存 0..13 的计数）。</summary>
    internal static bool PhaseTrace;

    /// <summary>诊断：逆预测 mode 直方图。</summary>
    internal static readonly int[] PredictModeHistogram = new int[15];

    /// <summary>诊断：Huffman 8 位快表命中 / 回退次数（测真实流的短码覆盖率）。</summary>
    internal static int HuffmanHitCount;

    internal static int HuffmanMissCount;

    /// <summary>
    /// 解码主图到调用方缓冲。整帧工作区与调色板展开区从共享池取用，解码过程不再新建整帧数组；
    /// 通道置换（RGBA 打包 uint 与目标 BGRA 字节序）在写出时一次完成，省掉一整帧中转拷贝。
    /// </summary>
    public static bool TryDecodeInto(ReadOnlySpan<byte> data, Span<byte> destination, int stride, out int width, out int height)
    {
        width = 0;
        height = 0;
        Error = Vp8lDecodeError.None;

        var reader = new Vp8lBitReader(data);
        if (!ReadHeader(ref reader, out width, out height)) return false;
        if (stride < width * 4) { Error = Vp8lDecodeError.DestinationTooSmall; return false; }
        if (destination.Length < (long)stride * (height - 1) + width * 4L) { Error = Vp8lDecodeError.DestinationTooSmall; return false; }

        var state = new DecodeState(width, height);
        if (!ReadTransforms(ref reader, state)) { Error = Vp8lDecodeError.InvalidData; return false; }

        var workWidth = state.CurrentWidth;
        var workHeight = state.CurrentHeight;
        if (workWidth <= 0 || workHeight <= 0) { Error = Vp8lDecodeError.InvalidData; return false; }

        var workLength = checked(workWidth * workHeight);
        using var workOwner = new PooledBuffer(workLength * 4);
        var work = workOwner.View;
        // 只有颜色索引变换才需要整帧展开缓冲；未出现该变换时保持 default（Dispose 空操作）。
        PooledBuffer expansionOwner = default;
        try
        {
            var current = MemoryMarshal.Cast<byte, uint>(work);

            // T-F08：三次 GetTimestamp 改 Diagnostics.Timing 门控（生产默认关闭，
            // bench --kernel 入口统一开启以保段归因输出）。
            var timing = ImgCs.Core.Diagnostics.Timing;
            var stageStart = timing ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
            if (!DecodeImage(ref reader, workWidth, workHeight, allowMeta: true, current))
            {
                Error = Vp8lDecodeError.InvalidData;
                return false;
            }

            var stageMid = timing ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
            var currentWidth = workWidth;
            for (var i = state.Transforms.Count - 1; i >= 0; i--)
            {
                var transform = state.Transforms[i];
                var transformStart = PhaseTrace ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                switch (transform.Kind)
                {
                    case TransformKind.ColorIndexing:
                    {
                        // 调色板展开改变行宽，无法原地进行：从池里取一块整帧缓冲作为展开结果。
                        if (currentWidth != transform.PackedWidth) { Error = Vp8lDecodeError.InvalidData; return false; }
                        var outputWidth = transform.WidthAtRead;
                        var outputLength = checked(outputWidth * workHeight);
                        if (outputLength != width * height) { Error = Vp8lDecodeError.InvalidData; return false; }
                        expansionOwner = new PooledBuffer(outputLength * 4);
                        var expanded = MemoryMarshal.Cast<byte, uint>(expansionOwner.View);
                        InverseColorIndexing(current, currentWidth, workHeight, transform, expanded, outputWidth);
                        current = expanded;
                        currentWidth = outputWidth;
                        break;
                    }

                    case TransformKind.SubtractGreen:
                        if (transform.WidthAtRead != currentWidth) { Error = Vp8lDecodeError.InvalidData; return false; }
                        InverseSubtractGreen(current);
                        break;

                    case TransformKind.Color:
                        if (transform.WidthAtRead != currentWidth) { Error = Vp8lDecodeError.InvalidData; return false; }
                        InverseColor(current, currentWidth, workHeight, transform);
                        break;

                    case TransformKind.Predictor:
                        if (transform.WidthAtRead != currentWidth) { Error = Vp8lDecodeError.InvalidData; return false; }
                        InversePredictor(current, currentWidth, workHeight, transform);
                        break;
                }

                if (PhaseTrace)
                {
                    var elapsed = (System.Diagnostics.Stopwatch.GetTimestamp() - transformStart) * 1000.0
                        / System.Diagnostics.Stopwatch.Frequency;
                    switch (transform.Kind)
                    {
                        case TransformKind.Predictor: LastPredictorMs += elapsed; break;
                        case TransformKind.Color: LastColorTransformMs += elapsed; break;
                        case TransformKind.SubtractGreen: LastSubtractGreenMs += elapsed; break;
                        default: LastOtherTransformMs += elapsed; break;
                    }
                }
            }

            if (currentWidth != width) { Error = Vp8lDecodeError.InvalidData; return false; }
            LastDims = (workWidth, workHeight, currentWidth);
            if (timing)
            {
                var stageEnd = System.Diagnostics.Stopwatch.GetTimestamp();
                var ticksToMs = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                LastPhaseMs = ((stageMid - stageStart) * ticksToMs, (stageEnd - stageMid) * ticksToMs);
            }

            PixelOps.RgbaToBgra(MemoryMarshal.AsBytes(current), width * 4, destination, stride, width, height);
            return true;
        }
        finally
        {
            expansionOwner.Dispose();
        }
    }

    /// <summary>VP8L 头部：签名、宽高、alpha 提示与版本。</summary>
    private static bool ReadHeader(ref Vp8lBitReader reader, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (reader.ReadBits(8) != 0x2F) { Error = Vp8lDecodeError.InvalidData; return false; }
        width = reader.ReadBits(14) + 1;
        height = reader.ReadBits(14) + 1;
        var alphaHint = reader.ReadBits(1);
        var version = reader.ReadBits(3);
        if (Trace) Log.Add($"header {width}x{height} alpha={alphaHint} ver={version}");
        if (version != 0) { Error = Vp8lDecodeError.InvalidData; return false; }
        if (!ImageSizeLimits.IsValidAboveDefault(width, height)) { Error = Vp8lDecodeError.InvalidData; return false; }
        return true;
    }

    private static bool ReadTransforms(ref Vp8lBitReader reader, DecodeState state)
    {
        var seen = new bool[4];
        while (reader.ReadBit() != 0)
        {
            var type = reader.ReadBits(2);
            if (Trace) Log.Add($"transform type={type}");
            if (type is < 0 or > 3 || seen[type]) return false;
            seen[type] = true;

            switch (type)
            {
                case 0:
                {
                    var bits = reader.ReadBits(3) + 2;
                    var widthAtRead = state.CurrentWidth;
                    var subWidth = DivRoundUp(state.CurrentWidth, 1 << bits);
                    var subHeight = DivRoundUp(state.CurrentHeight, 1 << bits);
                    var data = DecodeSubImage(ref reader, subWidth, subHeight);
                    if (data.Length == 0) return false;
                    state.Transforms.Add(new Transform { Kind = TransformKind.Predictor, Bits = bits, Data = data, WidthAtRead = widthAtRead });
                    break;
                }

                case 1:
                {
                    var bits = reader.ReadBits(3) + 2;
                    var widthAtRead = state.CurrentWidth;
                    var subWidth = DivRoundUp(state.CurrentWidth, 1 << bits);
                    var subHeight = DivRoundUp(state.CurrentHeight, 1 << bits);
                    var data = DecodeSubImage(ref reader, subWidth, subHeight);
                    if (data.Length == 0) return false;
                    state.Transforms.Add(new Transform { Kind = TransformKind.Color, Bits = bits, Data = data, WidthAtRead = widthAtRead });
                    break;
                }

                case 2:
                    state.Transforms.Add(new Transform { Kind = TransformKind.SubtractGreen, WidthAtRead = state.CurrentWidth });
                    break;

                case 3:
                {
                    var tableSize = reader.ReadBits(8) + 1;
                    var data = DecodeSubImage(ref reader, tableSize, 1);
                    if (data.Length == 0) return false;
                    var widthBits = tableSize <= 2 ? 3 : tableSize <= 4 ? 2 : tableSize <= 16 ? 1 : 0;
                    var widthAtRead = state.CurrentWidth;
                    state.CurrentWidth = DivRoundUp(state.CurrentWidth, 1 << widthBits);
                    state.Transforms.Add(new Transform
                    {
                        Kind = TransformKind.ColorIndexing,
                        Bits = widthBits,
                        Data = data,
                        WidthAtRead = widthAtRead,
                        PackedWidth = state.CurrentWidth,
                    });
                    break;
                }
            }
        }

        return true;
    }

    private static int DivRoundUp(int value, int divisor) => (value + divisor - 1) / divisor;

    /// <summary>
    /// 解码一幅 VP8L 子图（变换数据、meta 熵图）：结果需要长期保留，故按尺寸新建数组。
    /// 主图不走这里，主图写进池化缓冲（<see cref="TryDecodeInto"/>）。
    /// </summary>
    private static uint[] DecodeSubImage(ref Vp8lBitReader reader, int width, int height)
    {
        if (width <= 0 || height <= 0) return [];
        var pixels = new uint[width * height];
        return DecodeImage(ref reader, width, height, allowMeta: false, pixels) ? pixels : [];
    }

    private sealed class DecodeState
    {
        public DecodeState(int width, int height)
        {
            Width = width;
            Height = height;
            CurrentWidth = width;
            CurrentHeight = height;
        }

        public int Width { get; }

        public int Height { get; }

        public int CurrentWidth { get; set; }

        public int CurrentHeight { get; set; }

        public List<Transform> Transforms { get; } = [];
    }
}
