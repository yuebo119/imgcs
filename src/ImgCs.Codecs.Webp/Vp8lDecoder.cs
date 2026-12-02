// WebP 无损解码（VP8L 规范）：LSB 位流、规范前缀码、LZ77 + 颜色缓存、四种逆变换。
using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using ImgCs.Primitives.Memory;
using ImgCs.Core.Pixels;
using ImgCs.Core.Simd;

namespace ImgCs.Codecs.Webp;

internal ref struct Vp8lBitReader
{
    private readonly ReadOnlySpan<byte> _data;
    private int _bytePosition;
    private ulong _buffer;
    private int _bitCount;

    public Vp8lBitReader(ReadOnlySpan<byte> data)
    {
        _data = data;
        _bytePosition = 0;
        _buffer = 0;
        _bitCount = 0;
    }

    /// <summary>补足到至少 <paramref name="count"/> 位。bulk 形态一次读入多字节，段尾回退逐字节。</summary>
    /// AggressiveInlining（2026-11-29 汇编级简化）：JitDisasm 显示 TryReadBits 内每次位不足一次 call。</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private bool Refill(int count)
    {
        while (_bitCount < count)
        {
            if (_bitCount > 64 - 8)
            {
                break; // 缓冲放不下整字节（count ≤ 24 时不会到达，防御性保留）
            }

            if (_bytePosition + 8 <= _data.Length)
            {
                var chunk = BinaryPrimitives.ReadUInt64LittleEndian(_data.Slice(_bytePosition, 8));
                var takeBytes = (64 - _bitCount) >> 3;
                if (takeBytes == 0)
                {
                    break;
                }

                if (takeBytes > 8)
                {
                    takeBytes = 8;
                }

                var takeBits = takeBytes << 3;
                // takeBits == 64 时 (1UL << 64) 会被 C# 掩成位移 0，掩码须特判
                var mask = takeBits >= 64 ? ulong.MaxValue : (1UL << takeBits) - 1;
                _buffer |= (chunk & mask) << _bitCount;
                _bitCount += takeBits;
                _bytePosition += takeBytes;
                continue;
            }

            if (_bytePosition >= _data.Length) return false;
            _buffer |= (ulong)_data[_bytePosition++] << _bitCount;
            _bitCount += 8;
        }

        return _bitCount >= count;
    }

    public bool TryReadBits(int count, out int value)
    {
        value = 0;
        if (count < 0 || count > 24) return false;
        if (_bitCount < count && !Refill(count)) return false;

        value = (int)(_buffer & ((1UL << count) - 1));
        _buffer >>= count;
        _bitCount -= count;
        return true;
    }

    /// <summary>LSB 序查看低 8 位（不补位不消费；调用方须先用 <see cref="HasBits"/> 确认）。</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    public int PeekLsb8() => (int)(_buffer & 0xFF);

    /// <summary>缓冲中可用位数是否已达 <paramref name="count"/>（不含补位）。</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    public bool HasBits(int count) => _bitCount >= count;

    public int ReadBits(int count) => TryReadBits(count, out var value) ? value : 0;

    /// <summary>查看接下来的 <paramref name="count"/> 位但不消费（LSB 序，最低位是下一位）。</summary>
    public bool TryPeekBits(int count, out int value)
    {
        value = 0;
        if (count < 0 || count > 24) return false;
        if (_bitCount < count && !Refill(count)) return false;

        value = (int)(_buffer & ((1UL << count) - 1));
        return true;
    }

    /// <summary>丢弃 <paramref name="count"/> 位。调用方须先确保位足够（通常紧接一次成功的 TryPeekBits）。</summary>
    public void Consume(int count)
    {
        if (count <= 0) return;
        _buffer >>= count;
        _bitCount -= count;
    }

    public bool TryReadBit(out int bit)
    {
        bit = 0;
        if (_bitCount < 1 && !Refill()) return false;
        bit = (int)(_buffer & 1);
        _buffer >>= 1;
        _bitCount--;
        return true;
    }

    private bool Refill()
    {
        if (_bytePosition >= _data.Length) return false;
        _buffer |= (ulong)_data[_bytePosition++] << _bitCount;
        _bitCount += 8;
        return true;
    }

    public int ReadBit() => TryReadBit(out var bit) ? bit : 0;

    public int BitPosition => (_bytePosition * 8) - _bitCount;
}

/// <summary>
/// 规范前缀码：按码长与符号序构造；单叶子树不消费位。
/// 码长 ≤ 8 的符号走 8 位快表（表按 LSB 原始值索引，运行时无需反转位序），
/// 码长 9–15 从第 9 位继续逐位，段尾不足 8 位时退回完整逐位路径。
/// </summary>
internal sealed class Vp8lHuffman
{
    private const uint FastMiss = 0;

    private readonly int[] _counts = new int[16];
    private readonly int[] _firstCode = new int[16];
    private readonly int[] _firstSymbol = new int[16];
    private readonly int[] _symbols;
    private readonly bool _single;
    private readonly int _singleSymbol;

    /// <summary>快表项 = symbol | (length &lt;&lt; 16)；0 表示码长 &gt; 8 或非法。</summary>
    private readonly uint[] _fast = new uint[256];

    private Vp8lHuffman(int[] symbols, int[] counts, int singleSymbol)
    {
        _symbols = symbols;
        Array.Copy(counts, _counts, 16);
        _single = singleSymbol >= 0;
        _singleSymbol = singleSymbol;

        var code = 0;
        var index = 0;
        for (var length = 1; length <= 15; length++)
        {
            _firstCode[length] = code;
            _firstSymbol[length] = index;
            code += counts[length];
            index += counts[length];
            code <<= 1;
        }

        if (_single) return;

        for (var raw = 0; raw < 256; raw++)
        {
            var (symbol, length) = DecodeUpTo8(Reverse8(raw));
            if (length is > 0 and <= 8)
            {
                _fast[raw] = (uint)symbol | ((uint)length << 16);
            }
        }
    }

    public static Vp8lHuffman? Build(ReadOnlySpan<byte> codeLengths)
    {
        var stamp = Vp8lDecoder.ProfileMetaSplit ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
        var counts = new int[16];
        var nonzero = 0;
        var singleSymbol = -1;
        for (var i = 0; i < codeLengths.Length; i++)
        {
            var length = codeLengths[i];
            if (length == 0) continue;
            if (length > 15) return null;
            counts[length]++;
            nonzero++;
            singleSymbol = i;
        }

        if (nonzero == 0) return null;
        var symbols = new int[nonzero];
        var index = 0;
        for (var length = 1; length <= 15; length++)
        {
            for (var symbol = 0; symbol < codeLengths.Length; symbol++)
            {
                if (codeLengths[symbol] == length) symbols[index++] = symbol;
            }
        }

        var table = new Vp8lHuffman(symbols, counts, nonzero == 1 ? singleSymbol : -1);
        if (Vp8lDecoder.ProfileMetaSplit)
        {
            Vp8lDecoder.MetaBuildMs += Vp8lDecoder.EntropyTick(stamp);
            Vp8lDecoder.MetaBuildCalls++;
        }
        return table;
    }

    /// <summary>把 LSB 序的 8 位反转为 MSB 序：码字按 MSB 布局比较 firstCode。</summary>
    private static int Reverse8(int value)
    {
        value = ((value & 0xF0) >> 4) | ((value & 0x0F) << 4);
        value = ((value & 0xCC) >> 2) | ((value & 0x33) << 2);
        value = ((value & 0xAA) >> 1) | ((value & 0x55) << 1);
        return value;
    }

    /// <summary>按 MSB 序解释 8 位 look，返回命中的符号与码长；未命中返回 (0, 0)。</summary>
    private (int Symbol, int Length) DecodeUpTo8(int look)
    {
        var code = 0;
        for (var length = 1; length <= 8; length++)
        {
            var bit = (look >> (8 - length)) & 1;
            code = (code << 1) | bit;
            var limit = _firstCode[length] + _counts[length];
            if (code < limit)
            {
                var index = _firstSymbol[length] + code - _firstCode[length];
                return (index < _symbols.Length ? _symbols[index] : 0, length);
            }
        }

        return (0, 0);
    }

    /// <summary>
    /// 解码一个符号。超快路径（single 直返 / 8 位快表命中）保持最小体量强制内联，
    /// 其余（码长 &gt; 8 逐位续解 / 段尾不足 8 位 / 补位）拆到 <see cref="DecodeSlow"/>。
    /// 拆分依据（2026-11-29 JitDisasm）：拆分前主循环 DecodeImage 汇编里五个 Decode
    /// 调用点全部是真实 call（方法体含慢路径循环与 PhaseTrace 检查超出内联预算）；
    /// 诊断统计（HuffmanMissCount）随慢路径下沉，命中率改由总符号数减 miss 推导。
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    public int Decode(ref Vp8lBitReader bits)
    {
        if (_single) return _singleSymbol;

        if (bits.HasBits(8))
        {
            var entry = _fast[bits.PeekLsb8() & 0xFF];
            if (entry != FastMiss)
            {
                bits.Consume((int)(entry >> 16));
                return (int)(entry & 0xFFFF);
            }

            return DecodeLong(ref bits, bits.PeekLsb8());
        }

        return DecodeTail(ref bits);
    }

    /// <summary>长码路径：缓冲已有 ≥8 位且 8 位快表未命中（码长 &gt; 8），从第 9 位续解。不内联。</summary>
    private int DecodeLong(ref Vp8lBitReader bits, int raw)
    {
        if (Vp8lDecoder.PhaseTrace) Vp8lDecoder.HuffmanMissCount++;

        bits.Consume(8);
        var longCode = Reverse8(raw & 0xFF);
        for (var length = 9; length <= 15; length++)
        {
            var nextBit = bits.ReadBit();
            longCode = (longCode << 1) | nextBit;
            var limit = _firstCode[length] + _counts[length];
            if (longCode < limit)
            {
                var index = _firstSymbol[length] + longCode - _firstCode[length];
                return index < _symbols.Length ? _symbols[index] : 0;
            }
        }

        return 0;
    }

    /// <summary>段尾路径：缓冲不足 8 位，先尝试补位（补足后仍走快表与长码），补不了才逐位解。不内联。</summary>
    private int DecodeTail(ref Vp8lBitReader bits)
    {
        if (bits.TryPeekBits(8, out var raw))
        {
            var entry = _fast[raw & 0xFF];
            if (entry != FastMiss)
            {
                bits.Consume((int)(entry >> 16));
                return (int)(entry & 0xFFFF);
            }

            return DecodeLong(ref bits, raw);
        }

        // 段尾不足 8 位：完整逐位路径。
        var code = 0;
        for (var length = 1; length <= 15; length++)
        {
            if (!bits.TryReadBit(out var bit)) return 0;
            code = (code << 1) | bit;
            var limit = _firstCode[length] + _counts[length];
            if (code < limit)
            {
                var index = _firstSymbol[length] + code - _firstCode[length];
                return index < _symbols.Length ? _symbols[index] : 0;
            }
        }

        return 0;
    }
}

internal static class Vp8lDecoder
{
    internal static bool Trace;
    internal static readonly List<string> Log = [];

    /// <summary>段归因（诊断用）：主图熵解码与像素拷贝 / 逆变换。</summary>
    internal static (double EntropyMs, double InverseMs) LastPhaseMs;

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
        var work = BufferPool.Rent(workLength * 4, out var workView);
        byte[]? expansion = null;
        try
        {
            var current = MemoryMarshal.Cast<byte, uint>(workView);

            var stageStart = System.Diagnostics.Stopwatch.GetTimestamp();
            if (!DecodeImage(ref reader, workWidth, workHeight, allowMeta: true, current))
            {
                Error = Vp8lDecodeError.InvalidData;
                return false;
            }

            var stageMid = System.Diagnostics.Stopwatch.GetTimestamp();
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
                        expansion = BufferPool.Rent(outputLength * 4, out var expandedView);
                        var expanded = MemoryMarshal.Cast<byte, uint>(expandedView);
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
            var stageEnd = System.Diagnostics.Stopwatch.GetTimestamp();
            var ticksToMs = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            LastPhaseMs = ((stageMid - stageStart) * ticksToMs, (stageEnd - stageMid) * ticksToMs);

            PixelOps.RgbaToBgra(MemoryMarshal.AsBytes(current), width * 4, destination, stride, width, height);
            return true;
        }
        finally
        {
            BufferPool.Return(work);
            if (expansion is not null) BufferPool.Return(expansion);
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
        if (!DecodeOptions.Default.IsValid(width, height)) { Error = Vp8lDecodeError.InvalidData; return false; }
        return true;
    }

    /// <summary>
    /// 解码 ALPH 块里的无损图像流：隐式宽高，无签名与头部（容器规范 Alpha 节）。
    /// 输出取每个像素的绿色通道作为 alpha 值，写进调用方提供的缓冲（长度须不小于 width × height）：
    /// 原形态每次 new 一整帧字节数组返回，带 alpha 的 1080p 图就是 2 MB 的大对象堆分配。
    /// </summary>
    public static bool TryDecodeAlpha(ReadOnlySpan<byte> data, int width, int height, Span<byte> alpha)
    {
        Error = Vp8lDecodeError.None;
        if (alpha.Length < (long)width * height) return false;
        if (!DecodeOptions.Default.IsValid(width, height)) return false;

        var reader = new Vp8lBitReader(data);
        var state = new DecodeState(width, height);
        if (!ReadTransforms(ref reader, state)) return false;

        var workWidth = state.CurrentWidth;
        var workHeight = state.CurrentHeight;
        if (workWidth <= 0 || workHeight <= 0) return false;

        var workLength = checked(workWidth * workHeight);
        var work = BufferPool.Rent(workLength * 4, out var workView);
        byte[]? expansion = null;
        try
        {
            var current = MemoryMarshal.Cast<byte, uint>(workView);
            if (!DecodeImage(ref reader, workWidth, workHeight, allowMeta: true, current)) return false;

            var currentWidth = workWidth;
            for (var i = state.Transforms.Count - 1; i >= 0; i--)
            {
                var transform = state.Transforms[i];
                switch (transform.Kind)
                {
                    case TransformKind.ColorIndexing:
                    {
                        if (currentWidth != transform.PackedWidth) return false;
                        var outputWidth = transform.WidthAtRead;
                        var outputLength = checked(outputWidth * workHeight);
                        if (outputLength != width * height) return false;
                        expansion = BufferPool.Rent(outputLength * 4, out var expandedView);
                        var expanded = MemoryMarshal.Cast<byte, uint>(expandedView);
                        InverseColorIndexing(current, currentWidth, workHeight, transform, expanded, outputWidth);
                        current = expanded;
                        currentWidth = outputWidth;
                        break;
                    }

                    case TransformKind.SubtractGreen:
                        InverseSubtractGreen(current);
                        break;
                    case TransformKind.Color:
                        InverseColor(current, currentWidth, workHeight, transform);
                        break;
                    case TransformKind.Predictor:
                        InversePredictor(current, currentWidth, workHeight, transform);
                        break;
                }
            }

            if (currentWidth != width) return false;
            var pixelCount = width * height;
            for (var i = 0; i < pixelCount; i++) alpha[i] = (byte)(current[i] >> 8);
            return true;
        }
        finally
        {
            BufferPool.Return(work);
            if (expansion is not null) BufferPool.Return(expansion);
        }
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

        private static void InverseSubtractGreen(Span<uint> pixels)
        {
            for (var i = 0; i < pixels.Length; i++)
            {
                var argb = pixels[i];
                var green = (argb >> 8) & 0xFF;
                var red = ((argb >> 16) + green) & 0xFF;
                var blue = (argb + green) & 0xFF;
                pixels[i] = (argb & 0xFF00FF00) | (uint)(red << 16) | (uint)blue;
            }
        }

        private static void InverseColor(Span<uint> pixels, int width, int height, Transform transform)
        {
            var sizeBits = transform.Bits;
            var blockWidth = (width + (1 << sizeBits) - 1) >> sizeBits;
            var data = transform.Data;
            var dataLength = data.Length;
            var simd = ColorSimdEnabled && SimdCaps.Avx2;

            for (var y = 0; y < height; y++)
            {
                var rowStart = y * width;
                var blockRow = (y >> sizeBits) * blockWidth;
                var x = 0;
                while (x < width)
                {
                    var block = blockRow + (x >> sizeBits);
                    var blockEnd = Math.Min(((x >> sizeBits) + 1) << sizeBits, width);
                    if (block >= dataLength)
                    {
                        x = blockEnd;
                        continue;
                    }

                    // element 在整块内不变：旧形态每像素重算一次块索引并重读，16 个像素查 16 次。
                    var element = data[block];
                    var g2r = (sbyte)(int)(element & 0xFF);
                    var g2b = (sbyte)(int)((element >> 8) & 0xFF);
                    var r2b = (sbyte)(int)((element >> 16) & 0xFF);

                    if (simd)
                    {
                        var vg2r = Vector256.Create((int)g2r);
                        var vg2b = Vector256.Create((int)g2b);
                        var vr2b = Vector256.Create((int)r2b);
                        var lowByte = Vector256.Create(0xFF);
                        var lowByteU = Vector256.Create(0xFFu);
                        var keepU = Vector256.Create(0xFF00FF00u);
                        ref var pixelRef = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(pixels);
                        var i = x;
                        for (; i + 8 <= blockEnd; i += 8)
                        {
                            var v = Vector256.LoadUnsafe(ref pixelRef, (nuint)(rowStart + i));
                            var green = Vector256.ShiftRightLogical(v, 8) & lowByteU;
                            var red = Vector256.ShiftRightLogical(v, 16) & lowByteU;
                            var blue = v & lowByteU;
                            var sg = Vector256.ShiftRightArithmetic(Vector256.ShiftLeft(green, 24).AsInt32(), 24);
                            var newRed = (red.AsInt32()
                                + Vector256.ShiftRightArithmetic(System.Runtime.Intrinsics.X86.Avx2.MultiplyLow(vg2r, sg), 5)) & lowByte;
                            var sr = Vector256.ShiftRightArithmetic(Vector256.ShiftLeft(newRed.AsUInt32(), 24).AsInt32(), 24);
                            var newBlue = (blue.AsInt32()
                                + Vector256.ShiftRightArithmetic(System.Runtime.Intrinsics.X86.Avx2.MultiplyLow(vg2b, sg), 5)
                                + Vector256.ShiftRightArithmetic(System.Runtime.Intrinsics.X86.Avx2.MultiplyLow(vr2b, sr), 5)) & lowByte;
                            var result = (v & keepU)
                                | Vector256.ShiftLeft(newRed.AsUInt32(), 16)
                                | newBlue.AsUInt32();
                            Vector256.StoreUnsafe(result, ref pixelRef, (nuint)(rowStart + i));
                        }

                        for (; i < blockEnd; i++)
                        {
                            ScalarColor(pixels, rowStart + i, g2r, g2b, r2b);
                        }
                    }
                    else
                    {
                        for (var i = x; i < blockEnd; i++)
                        {
                            ScalarColor(pixels, rowStart + i, g2r, g2b, r2b);
                        }
                    }

                    x = blockEnd;
                }
            }
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        private static void ScalarColor(Span<uint> pixels, int index, sbyte g2r, sbyte g2b, sbyte r2b)
        {
            var argb = pixels[index];
            var green = (int)((argb >> 8) & 0xFF);
            var red = (int)((argb >> 16) & 0xFF);
            var blue = (int)argb & 0xFF;
            var newRed = (red + ColorDelta(g2r, green)) & 0xFF;
            var newBlue = (blue + ColorDelta(g2b, green) + ColorDelta(r2b, newRed)) & 0xFF;
            pixels[index] = (argb & 0xFF00FF00) | (uint)(newRed << 16) | (uint)newBlue;
        }

        private static int ColorDelta(sbyte transform, int color)
        {
            var c = (sbyte)color;
            return (transform * c) >> 5;
        }

        private static void InversePredictor(Span<uint> pixels, int width, int height, Transform transform)
        {
            var sizeBits = transform.Bits;
            var blockWidth = (width + (1 << sizeBits) - 1) >> sizeBits;
            var modes = transform.Data;
            var modeCount = modes.Length;
            var useM12Prefix = M12PrefixEnabled && SimdCaps.Ssse3 && SimdCaps.Sse41;
            var useM2Vector = M2VectorEnabled && SimdCaps.Avx2;
            if (Vp8lDecoder.PhaseTrace) Vp8lDecoder.PredictModeHistogram[0] = modeCount;

            // 行基址、上邻行基址、mode 行偏移与「有无上邻行」提到内层循环外；
            // 边界（首行 / 首列 / 末列）一次性分派，避免每像素重复判断。
            for (var y = 0; y < height; y++)
            {
                var rowStart = y * width;
                var topStart = rowStart - width;
                var modeRow = (y >> sizeBits) * blockWidth;
                var hasTop = y > 0;

                // 按 tile 分派：mode 每 16×16 像素读一次。m1（V_PRED，预测值 = 左邻）
                // 实测占 UiLow 100%、Gradient 97%，单独走一条只含「读左邻 + Add + 写」的循环，
                // 消除每像素的 4 次邻域读取与 14 路 switch（BL-22 证伪 tile 提级后锁定的瓶颈）。
                var tileX = 0;
                while (tileX < width)
                {
                    var tileBlock = modeRow + (tileX >> sizeBits);
                    var tileMode = tileBlock < modeCount ? (int)((modes[tileBlock] >> 8) & 0xFF) : 0;
                    if (Vp8lDecoder.PhaseTrace) Vp8lDecoder.PredictModeHistogram[1 + Math.Min(tileMode, 13)]++;
                    var tileEnd = Math.Min(((tileX >> sizeBits) + 1) << sizeBits, width);

                    if (tileMode == 1)
                    {
                        var start = tileX;
                        if (start == 0)
                        {
                            // 首列：mode 退化为 2（有上邻取 top）或 0（原点取常量）
                            pixels[rowStart] = Vp8lPredict.Add(
                                pixels[rowStart],
                                hasTop ? pixels[topStart] : 0xFF000000u);
                            start = 1;
                        }

                        // m1 前缀和（WL-N2）实测四语料 B/A 0.991-1.008 不可判定（2026-11-30）：
                        // m1 逐像素是单条 load-add-store 依赖链、只读 1 次邻域，OoO 已把它跑到
                        // 吞吐上限；4 像素批的两级 shuffle 前缀和不比单链快（m12 的收益来自消
                        // 4 次邻域读取与 clamp 分支，m1 没有这些开销）。保留逐像素路径。
                        for (var i = start; i < tileEnd; i++)
                        {
                            var index = rowStart + i;
                            pixels[index] = Vp8lPredict.Add(pixels[index], pixels[index - 1]);
                        }

                        tileX = tileEnd;
                        continue;
                    }

                    if (tileMode == 12 && useM12Prefix && hasTop
                        && tileEnd - tileX >= 8)
                    {
                        // m12（ClampAddSubtractFull，pred = clamp(left + top - topLeft)）前缀和路径。
                        // 递推 X[i] = clamp(X[i-1] + a[i]) + r[i]，其中 a[i] = top[i] - top[i-1]
                        // 只依赖上一行（行内可预计算），r[i] 为残差；clamp 不触发时严格退化为
                        // X[i] = X[i-1] + d[i]（d = a + r）的 byte 域前缀和，4 像素一批。
                        // 批内 4 步的 clamp 用 short 域精确检测（vX 右移 1 像素插 carry 后与 a
                        // 相加，逐通道比较 [0,255]）：检测通过则前缀和结果与逐像素递推逐字节一致，
                        // 不过则该批回退标量重算（结果同样逐字节一致）。PhotoLike 判定流实测
                        // clamp 触发率 3.027%，约 88.5% 的批走向量路径。
                        var start = tileX;
                        if (start == 0)
                        {
                            // 首列：m12 退化为 top（left 与 topLeft 为不透明黑时 clamp 饱和到 top）
                            pixels[rowStart] = Vp8lPredict.Add(pixels[rowStart], pixels[topStart]);
                            start = 1;
                        }

                        ref var pixRef = ref System.Runtime.CompilerServices.Unsafe.As<uint, byte>(
                            ref System.Runtime.InteropServices.MemoryMarshal.GetReference(pixels));
                        var i = start;
                        for (; i + 4 <= tileEnd; i += 4)
                        {
                            // 批首 carry = 行内前一像素重建值（回退批后从内存取到真实值，链自然接续）
                            var carry = System.Runtime.CompilerServices.Unsafe.Add(
                                ref System.Runtime.InteropServices.MemoryMarshal.GetReference(pixels), rowStart + i - 1);
                            var carryVec = Vector128.CreateScalarUnsafe(carry).AsByte();

                            // r = 残差（写入前的像素值），top = 上一行同列 4 像素
                            var rVec = Vector128.LoadUnsafe(
                                ref System.Runtime.CompilerServices.Unsafe.Add(ref pixRef, (nint)((rowStart + i) * 4)));
                            var topVec = Vector128.LoadUnsafe(
                                ref System.Runtime.CompilerServices.Unsafe.Add(ref pixRef, (nint)((topStart + i) * 4)));

                            // topShifted[i] = top[i-1]（lane0 为界外值，单独插入）
                            var topShifted = Ssse3.Shuffle(topVec, M12Shift1Ctrl);
                            var topPrevVec = Vector128.CreateScalarUnsafe(System.Runtime.CompilerServices.Unsafe.Add(
                                ref System.Runtime.InteropServices.MemoryMarshal.GetReference(pixels), topStart + i - 1)).AsByte();
                            topShifted = Sse2.Or(Sse2.AndNot(M12Pixel0Mask, topPrevVec), Sse2.And(M12Pixel0Mask, topShifted));

                            // a = top - topShifted（byte 域模 256），d = a + r
                            var aVec = Sse2.Subtract(topVec, topShifted);
                            var dVec = Sse2.Add(aVec, rVec);

                            // byte 域前缀和：shift1（4 字节）+ shift2（8 字节）两级
                            var v1 = Sse2.Add(dVec, Ssse3.Shuffle(dVec, M12Shift1Ctrl));
                            var v2 = Sse2.Add(v1, Ssse3.Shuffle(v1, M12Shift2Ctrl));

                            // X = carry + 前缀和（byte 域模 256，即无 clamp 假设下的重建值）
                            var xVec = Sse2.Add(v2, Ssse3.Shuffle(carryVec, M12BcastCtrl));

                            // clamp 检测：P[j] = X[j-1] + a[j]，X[-1] = carry。
                            // xExt = [carry, X0, X1, X2]（vX 右移 1 像素，lane0 插 carry）
                            var xShuffled = Ssse3.Shuffle(xVec, M12ShiftRightCtrl);
                            var xExt = Sse2.Or(Sse2.AndNot(M12Pixel0Mask, carryVec), Sse2.And(M12Pixel0Mask, xShuffled));
                            var xLo = M12ZeroExtendWiden(xExt, lower: true);
                            var xHi = M12ZeroExtendWiden(xExt, lower: false);
                            // a 的真值域是 [-255,255]（top - topLeft 的 byte 域差），原形态对 aVec
                            // 符号扩展只还原 [-128,127]，|真值|>127 时检测近似（真实语料实测漏判 0 批，
                            // 但理论上不完备）。改为零扩展 top/topShifted 后 int16 相减，检测域与真值一致。
                            var aLo = Sse2.Subtract(M12ZeroExtendWiden(topVec, lower: true), M12ZeroExtendWiden(topShifted, lower: true));
                            var aHi = Sse2.Subtract(M12ZeroExtendWiden(topVec, lower: false), M12ZeroExtendWiden(topShifted, lower: false));
                            var dLo = Sse2.Add(xLo, aLo);
                            var dHi = Sse2.Add(xHi, aHi);
                            var bad = Sse2.Or(
                                Sse2.Or(Sse2.CompareGreaterThan(dLo, M12Max255), Sse2.CompareGreaterThan(M12Zero, dLo)),
                                Sse2.Or(Sse2.CompareGreaterThan(dHi, M12Max255), Sse2.CompareGreaterThan(M12Zero, dHi)));
                            var badMask = Sse2.MoveMask(Sse2.PackSignedSaturate(bad, bad));
                            if (PhaseTrace) M12Batches++;

                            if (badMask == 0)
                            {
                                // 批内 4 步均无 clamp：前缀和结果即真实递推结果
                                ref var dst = ref System.Runtime.CompilerServices.Unsafe.Add(ref pixRef, (nint)((rowStart + i) * 4));
                                System.Runtime.CompilerServices.Unsafe.WriteUnaligned(ref dst, xVec);
                            }
                            else
                            {
                                // 有 clamp：该批 4 像素退回逐像素递推（left 从内存取真实值）
                                for (var j = i; j < i + 4 && j < tileEnd; j++)
                                {
                                    var index = rowStart + j;
                                    pixels[index] = Vp8lPredict.Add(
                                        pixels[index],
                                        Vp8lPredict.Predict(12, pixels[index - 1], pixels[topStart + j], 0, pixels[topStart + j - 1]));
                                }

                            }
                        }

                        // 尾部不足 4 像素走逐像素
                        for (; i < tileEnd; i++)
                        {
                            var index = rowStart + i;
                            pixels[index] = Vp8lPredict.Add(
                                pixels[index],
                                Vp8lPredict.Predict(12, pixels[index - 1], pixels[topStart + i], 0, pixels[topStart + i - 1]));
                        }

                        tileX = tileEnd;
                        continue;
                    }

                    if (tileMode == 2)
                    {
                        // m2（T_PRED，预测 = 上邻）：每像素独立，8 像素一批 paddb 即可，
                        // 无需行内递推。仓库流 Gradient 100% 是 m2（旧形态走通用 14 路分派）。
                        var start = tileX;
                        if (!hasTop)
                        {
                            // 首行退化为 left（原点取常量），与原语义一致。
                            if (start == 0)
                            {
                                pixels[rowStart] = Vp8lPredict.Add(pixels[rowStart], 0xFF000000u);
                                start = 1;
                            }

                            for (var i = start; i < tileEnd; i++)
                            {
                                var index = rowStart + i;
                                pixels[index] = Vp8lPredict.Add(pixels[index], pixels[index - 1]);
                            }
                        }
                        else if (useM2Vector && tileEnd - start >= 8)
                        {
                            // m2 只依赖上邻，每像素独立：8 像素一批 paddb（逐字节模 256，
                            // 与 Vp8lPredict.Add 的 SWAR 语义一致），无需行内递推。
                            ref var byteRef = ref System.Runtime.CompilerServices.Unsafe.As<uint, byte>(
                                ref System.Runtime.InteropServices.MemoryMarshal.GetReference(pixels));
                            var i = start;
                            for (; i + 8 <= tileEnd; i += 8)
                            {
                                ref var dstRef = ref System.Runtime.CompilerServices.Unsafe.Add(
                                    ref byteRef, (nint)((rowStart + i) * 4));
                                ref var topRef = ref System.Runtime.CompilerServices.Unsafe.Add(
                                    ref byteRef, (nint)((topStart + i) * 4));
                                var v = Vector256.LoadUnsafe(ref dstRef);
                                var t = Vector256.LoadUnsafe(ref topRef);
                                Vector256.StoreUnsafe(Vector256.Add(v, t), ref dstRef);
                            }

                            for (; i < tileEnd; i++)
                            {
                                var index = rowStart + i;
                                pixels[index] = Vp8lPredict.Add(pixels[index], pixels[topStart + i]);
                            }
                        }
                        else
                        {
                            // m2 只依赖上邻，省掉通用路径的 4 次邻域读取与 14 路分派。
                            for (var i = start; i < tileEnd; i++)
                            {
                                var index = rowStart + i;
                                pixels[index] = Vp8lPredict.Add(pixels[index], pixels[topStart + i]);
                            }
                        }

                        tileX = tileEnd;
                        continue;
                    }

                    for (var x = tileX; x < tileEnd; x++)
                    {
                    var index = rowStart + x;
                    var mode = tileMode;

                    uint left, top, topLeft, topRight;
                    if (!hasTop)
                    {
                        // 首行：上邻三个采样退化为不透明黑；模式退化为 left（原点为常量）。
                        left = x > 0 ? pixels[index - 1] : 0xFF000000u;
                        top = 0xFF000000u;
                        topLeft = 0xFF000000u;
                        topRight = 0xFF000000u;
                        mode = x == 0 ? 0 : 1;
                    }
                    else if (x == 0)
                    {
                        // 首列：模式退化为 top；左邻与左上退化为不透明黑。
                        left = 0xFF000000u;
                        top = pixels[topStart];
                        topLeft = 0xFF000000u;
                        topRight = width > 1 ? pixels[topStart + 1] : 0xFF000000u;
                        mode = 2;
                    }
                    else
                    {
                        left = pixels[index - 1];
                        top = pixels[topStart + x];
                        topLeft = pixels[topStart + x - 1];
                        topRight = x + 1 < width ? pixels[topStart + x + 1] : pixels[rowStart];
                        if (PhaseTrace && tileMode == 12)
                        {
                            M12Total++;
                            if (M12ClampTriggers(left, top, topLeft)) M12ClampHits++;
                        }
                    }

                    pixels[index] = Vp8lPredict.Add(pixels[index], Vp8lPredict.Predict(mode, left, top, topRight, topLeft));
                    }
                    tileX = tileEnd;
                }
            }
        }

        private static int Channel(uint pixel, int shift) => (int)((pixel >> (shift * 8)) & 0xFF);

    /// <summary>插针态：m12 的 clamp 是否会在任一通道触发（left + top - topLeft 越出 [0,255]）。</summary>
    private static bool M12ClampTriggers(uint left, uint top, uint topLeft)
    {
        for (var shift = 0; shift < 4; shift++)
        {
            var v = Channel(left, shift) + Channel(top, shift) - Channel(topLeft, shift);
            if (v < 0 || v > 255) return true;
        }
        return false;
    }

        private static int Clamp(int value) => value < 0 ? 0 : value > 255 ? 255 : value;

        private static uint Combine(int alpha, int red, int green, int blue) =>
            (uint)(alpha << 24 | red << 16 | green << 8 | blue);

        private static uint AddPixels(uint a, uint b) =>
            Combine((Channel(a, 3) + Channel(b, 3)) & 0xFF,
                    (Channel(a, 2) + Channel(b, 2)) & 0xFF,
                    (Channel(a, 1) + Channel(b, 1)) & 0xFF,
                    (Channel(a, 0) + Channel(b, 0)) & 0xFF);

        /// <summary>调色板展开：行宽从 packedWidth 变为 outputWidth，结果写入调用方提供的整帧缓冲。</summary>
        private static void InverseColorIndexing(
            ReadOnlySpan<uint> pixels, int packedWidth, int height, Transform transform, Span<uint> output, int outputWidth)
        {
            var tableSize = transform.Data.Length;
            var widthBits = transform.Bits;

            if (packedWidth <= 0) return;

            var table = new uint[Math.Max(1, tableSize)];
            var last = 0u;
            for (var i = 0; i < tableSize && i < transform.Data.Length; i++)
            {
                last = AddPixels(transform.Data[i], last) & 0xFFFFFFFF;
                table[i] = last;
            }

            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < packedWidth; x++)
                {
                    var packed = (int)((pixels[y * packedWidth + x] >> 8) & 0xFF);
                    if (widthBits == 0)
                    {
                        output[y * outputWidth + x] = Index(packed);
                        continue;
                    }

                    var bundle = 1 << widthBits;
                    var mask = (1 << (8 >> widthBits)) - 1;
                    for (var i = 0; i < bundle; i++)
                    {
                        var targetX = x * bundle + i;
                        if (targetX >= outputWidth) continue;
                        var index = (packed >> (i * (8 >> widthBits))) & mask;
                        output[y * outputWidth + targetX] = Index(index);
                    }
                }
            }

            uint Index(int index) => index < table.Length ? table[index] : 0u;
        }

    private enum TransformKind
    {
        Predictor,
        Color,
        SubtractGreen,
        ColorIndexing,
    }

    private sealed class Transform
    {
        public TransformKind Kind;
        public int Bits;
        public uint[] Data = [];

        public int WidthAtRead;

        public int PackedWidth;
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

    /// <summary>解码一幅图像到调用方提供的缓冲；<paramref name="pixels"/> 至少容纳 width×height。</summary>
    private static bool DecodeImage(ref Vp8lBitReader reader, int width, int height, bool allowMeta, Span<uint> pixels)
    {
        if (Trace) Log.Add($"enter {width}x{height} meta={allowMeta}");
        if (width <= 0 || height <= 0 || pixels.Length < (long)width * height) return false;

        // 颜色缓存
        var cacheEnabled = reader.ReadBit() != 0;
        var cacheBits = 0;
        var cache = Array.Empty<uint>();
        var metaProf = ProfileMetaSplit;
        var outerStamp = metaProf ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
        if (cacheEnabled)
        {
            cacheBits = reader.ReadBits(4);
            if (Trace) Log.Add($"cache bits={cacheBits}");
            if (cacheBits is < 1 or > 11) { Error = Vp8lDecodeError.InvalidData; return false; }
            cache = new uint[1 << cacheBits];
        }
        if (metaProf) { MetaCacheMs += EntropyTick(outerStamp); outerStamp = System.Diagnostics.Stopwatch.GetTimestamp(); }

        Vp8lHuffman?[] singleGroup = [];
        Vp8lHuffman?[][]? groups = null;
        var prefixBits = 0;
        uint[]? entropyImage = null;
        var entropyWidth = 0;

        if (allowMeta)
        {
            if (reader.ReadBit() != 0)
            {
                prefixBits = reader.ReadBits(3) + 2;
                if (Trace) Log.Add($"meta prefixBits={prefixBits}");
                entropyWidth = DivRoundUp(width, 1 << prefixBits);
                var entropyHeight = DivRoundUp(height, 1 << prefixBits);
                entropyImage = DecodeSubImage(ref reader, entropyWidth, entropyHeight);
                if (entropyImage.Length == 0) { Error = Vp8lDecodeError.InvalidData; return false; }

                var maxCode = 0;
                for (var i = 0; i < entropyImage.Length; i++)
                {
                    var code = (int)((entropyImage[i] >> 8) & 0xFFFF);
                    if (code > maxCode) maxCode = code;
                }

                if (metaProf) { MetaMaxCode = maxCode; MetaSubMs += EntropyTick(outerStamp); outerStamp = System.Diagnostics.Stopwatch.GetTimestamp(); }
                groups = new Vp8lHuffman?[maxCode + 1][];
                if (metaProf) _usedGroups = new bool[maxCode + 1];
                for (var i = 0; i < groups.Length; i++)
                {
                    groups[i] = ReadGroup(ref reader, cache.Length);
                    if (metaProf) MetaGroupsRead++;
                    if (groups[i][0] is null) { Error = Vp8lDecodeError.InvalidData; return false; }
                }
            }
            else
            {
                singleGroup = ReadGroup(ref reader, cache.Length);
                if (metaProf) MetaGroupsRead++;
                if (singleGroup[0] is null) { Error = Vp8lDecodeError.InvalidData; return false; }
            }
        }
        else
        {
            singleGroup = ReadGroup(ref reader, cache.Length);
            if (metaProf) MetaGroupsRead++;
            if (singleGroup[0] is null) { Error = Vp8lDecodeError.InvalidData; return false; }
        }
        if (metaProf) { MetaGroupMs += EntropyTick(outerStamp); }

        var prof = ProfileEntropySplit;
        var stamp = prof ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
        if (PhaseTrace) LastCacheSize = cache.Length;
        var position = 0;
        var total = width * height;

        while (position < total)
        {
            var group = singleGroup;
            if (groups is not null)
            {
                var x = position % width;
                var y = position / width;
                var entropyIndex = (y >> prefixBits) * entropyWidth + (x >> prefixBits);
                var meta = entropyIndex < entropyImage!.Length ? (int)((entropyImage[entropyIndex] >> 8) & 0xFFFF) : 0;
                if (meta >= groups.Length) { Error = Vp8lDecodeError.InvalidData; return false; }
                if (metaProf && _usedGroups is not null) _usedGroups[meta] = true;
                group = groups[meta];
            }

            if (prof) { LastEntropySplit.RestMs += EntropyTick(stamp); stamp = System.Diagnostics.Stopwatch.GetTimestamp(); }

            var green = group[0]?.Decode(ref reader) ?? 0;
            if (PhaseTrace) SymbolCounts.Green++;
            if (Trace && position < 12) Log.Add($"pos={position} s={green}");

            if (green < 256)
            {
                var red = group[1]?.Decode(ref reader) ?? 0;
                var blue = group[2]?.Decode(ref reader) ?? 0;
                var alpha = group[3]?.Decode(ref reader) ?? 0;
                if (PhaseTrace) SymbolCounts.OtherComponents += 3;
                if (Trace && position < 6) Log.Add($"  rgba=({red},{green},{blue},{alpha})");
                var pixel = (uint)(alpha << 24 | red << 16 | green << 8 | blue);
                pixels[position++] = pixel;
                var cacheStamp = prof ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
                if (cache.Length != 0) InsertCache(pixel);
                if (prof) { EntropyInsertCacheMs += EntropyTick(cacheStamp); }
                if (prof) { LastEntropySplit.SymbolMs += EntropyTick(stamp); stamp = System.Diagnostics.Stopwatch.GetTimestamp(); }
                if (prof) { LastEntropySplit.RestMs += EntropyTick(stamp); stamp = System.Diagnostics.Stopwatch.GetTimestamp(); }
                continue;
            }

            if (green < 280)
            {
                var lengthCode = green - 256;
                var length = ReadPrefixValue(ref reader, lengthCode);
                var distanceCode = group[4]?.Decode(ref reader) ?? 0;
                var distance = ReadPrefixValue(ref reader, distanceCode);
                distance = Vp8lDistance.MapDistance(distance, width);

                var source = position - distance;
                if (source < 0) { Error = Vp8lDecodeError.InvalidData; return false; }
                if (PhaseTrace)
                {
                    var clipped = Math.Min(length, total - position);
                    CopyShape.CopyOps++;
                    CopyTotalDistance += distance;
                    if (distance >= length) CopyShape.NonOverlapPixels += clipped;
                    else CopyShape.OverlapPixels += clipped;
                    // 长度直方图（只记本流前 CopyHistogramMaxLength 次，控制诊断开销）
                    if (CopyShape.CopyOps <= CopyHistogramMaxLength)
                    {
                        var bucket = length <= 8 ? length - 1 : length <= 64 ? 8 + ((length - 9) >> 3) : 24;
                        CopyLengthHistogram[bucket]++;
                    }
                }

                if (prof) { LastEntropySplit.SymbolMs += EntropyTick(stamp); stamp = System.Diagnostics.Stopwatch.GetTimestamp(); }

                var available = Math.Min(length, total - position);
                if (distance == 1 && available >= 4)
                {
                    // distance=1：源恒为左邻像素，整段复制同一个值（Gradient 流占 622 万像素的全部）。
                    // 用向量广播一次写 8 像素，且哈希只算一次（重复值哈希相同），替代每像素一次乘加。
                    var fill = pixels[position - 1];
                    var fillIndex = cache.Length == 0 ? 0 : (int)(unchecked(0x1e35a7bd * fill) >> (32 - cacheBits));
                    var vec = System.Runtime.Intrinsics.Vector256.Create(fill);
                    var i = 0;
                    if (SimdCaps.Vector256Accelerated)
                    {
                        ref var dst = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(pixels);
                        for (; i + 8 <= available; i += 8)
                        {
                            System.Runtime.Intrinsics.Vector256.StoreUnsafe(vec, ref dst, (nuint)(position + i));
                        }
                    }

                    for (; i < available; i++) pixels[position + i] = fill;
                    position += available;
                    if (cache.Length != 0) cache[fillIndex] = fill;
                    if (PhaseTrace) SymbolCounts.CopyPixels += length;
                    if (prof) { LastEntropySplit.CopyMs += EntropyTick(stamp); stamp = System.Diagnostics.Stopwatch.GetTimestamp(); }
                    continue;
                }

                // 颜色缓存关闭且距离够长时，整段复制按周期块搬（memmove）而不是逐像素：
                // 复制模式以 distance 为周期重复，每次搬 min(distance, 剩余) 个像素必然相位对齐。
                // 距离 ≥ 8 像素（32 字节）才值得，短距离的块搬调用开销大于逐像素。
                // 缓存开启时不能走这条：被复制的每个像素都要更新缓存，否则后续缓存码会解错。
                if (cache.Length == 0 && distance >= 8)
                {
                    var remaining = available;
                    ref var pixBase = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(pixels);
                    while (remaining > 0)
                    {
                        var chunk = Math.Min(distance, remaining);

                        // 小 chunk（≤32 像素）走 Vector256 直拷，免 Span.CopyTo 的 memmove 调用
                        // 启动开销（判定流 PhotoLike 平均 chunk 16 像素、约 39 万次调用累计可观测；
                        // LZ77 拷贝段占该语料熵段 35.2%）。chunk ≤ distance 保证源与目标区间
                        // 不重叠，复制方向无关。大 chunk 仍走 CopyTo（带宽形态）。
                        if (chunk <= 32 && SimdCaps.Vector256Accelerated)
                        {
                            ref var srcRef = ref System.Runtime.CompilerServices.Unsafe.Add(ref pixBase, position - distance);
                            ref var dstRef = ref System.Runtime.CompilerServices.Unsafe.Add(ref pixBase, position);
                            var c = 0;
                            for (; c + 8 <= chunk; c += 8)
                            {
                                System.Runtime.Intrinsics.Vector256.StoreUnsafe(
                                    System.Runtime.Intrinsics.Vector256.LoadUnsafe(ref srcRef, (nuint)c),
                                    ref dstRef, (nuint)c);
                            }

                            for (; c < chunk; c++)
                            {
                                System.Runtime.CompilerServices.Unsafe.Add(ref dstRef, c) =
                                    System.Runtime.CompilerServices.Unsafe.Add(ref srcRef, c);
                            }
                        }
                        else
                        {
                            pixels.Slice(position - distance, chunk).CopyTo(pixels.Slice(position));
                        }

                        position += chunk;
                        remaining -= chunk;
                    }

                    if (PhaseTrace) SymbolCounts.CopyPixels += length;
                    if (prof) { LastEntropySplit.CopyMs += EntropyTick(stamp); stamp = System.Diagnostics.Stopwatch.GetTimestamp(); }
                    continue;
                }

                for (var i = 0; i < length && position < total; i++)
                {
                    var pixel = pixels[position - distance];
                    pixels[position++] = pixel;
                    if (cache.Length != 0) InsertCache(pixel);
                }

                if (PhaseTrace) SymbolCounts.CopyPixels += length;
                if (prof) { LastEntropySplit.CopyMs += EntropyTick(stamp); stamp = System.Diagnostics.Stopwatch.GetTimestamp(); }

                continue;
            }

        var cacheIndex = green - 280;
        if (PhaseTrace) SymbolCounts.CacheHits++;
        if (cacheIndex >= cache.Length) { Error = Vp8lDecodeError.InvalidData; return false; }
        var cached = cache[cacheIndex];
        pixels[position++] = cached;
        if (cache.Length != 0) InsertCache(cached);
            if (prof) { LastEntropySplit.RestMs += EntropyTick(stamp); stamp = System.Diagnostics.Stopwatch.GetTimestamp(); }
        }

        if (Trace) Log.Add($"exit {width}x{height} pixels={total} cache={cache.Length}");
        return true;

        void InsertCache(uint pixel)
        {
            if (cache.Length == 0) return;
            var index = (int)(unchecked(0x1e35a7bd * pixel) >> (32 - cacheBits));
            cache[index] = pixel;
        }
    }

    private static Vp8lHuffman?[] ReadGroup(ref Vp8lBitReader reader, int cacheSize)
    {
        var group = new Vp8lHuffman?[5];
        group[0] = ReadPrefixCode(ref reader, 256 + 24 + cacheSize);
        if (group[0] is null) { Error = Vp8lDecodeError.InvalidData; return group; }
        group[1] = ReadPrefixCode(ref reader, 256);
        if (group[1] is null) { Error = Vp8lDecodeError.InvalidData; return group; }
        group[2] = ReadPrefixCode(ref reader, 256);
        if (group[2] is null) { Error = Vp8lDecodeError.InvalidData; return group; }
        group[3] = ReadPrefixCode(ref reader, 256);
        if (group[3] is null) { Error = Vp8lDecodeError.InvalidData; return group; }
        group[4] = ReadPrefixCode(ref reader, 40);
        if (group[4] is null) { Error = Vp8lDecodeError.InvalidData; return group; }
        return group;
    }

    private static Vp8lHuffman? ReadPrefixCode(ref Vp8lBitReader reader, int alphabetSize)
    {
        if (Trace) Log.Add($"code@{reader.BitPosition} alphabet={alphabetSize}");
        var simple = reader.ReadBit() != 0;
        if (Trace) Log.Add($"code alphabet={alphabetSize} simple={simple}");
        var lengths = new byte[alphabetSize];

        if (simple)
        {
            var numSymbols = reader.ReadBits(1) + 1;
            var firstIs8Bits = reader.ReadBits(1);
            var symbol0 = reader.ReadBits(1 + 7 * firstIs8Bits);
            if (Trace) Log.Add($"  simple syms={numSymbols} s0={symbol0}");
            if (symbol0 >= alphabetSize) { Error = Vp8lDecodeError.InvalidData; return null; }
            lengths[symbol0] = 1;
            if (numSymbols == 2)
            {
                var symbol1 = reader.ReadBits(8);
                if (symbol1 >= alphabetSize) { Error = Vp8lDecodeError.InvalidData; return null; }
                lengths[symbol1] = 1;
            }

            if (Trace)
        {
            var nz = new List<string>();
            for (var i = 0; i < lengths.Length && nz.Count < 12; i++) if (lengths[i] != 0) nz.Add($"{i}:{lengths[i]}");
            Log.Add($"  lengths {string.Join(",", nz)}");
        }

        return Vp8lHuffman.Build(lengths);
        }

        var numCodeLengths = 4 + reader.ReadBits(4);
        if (Trace) Log.Add($"  after numCodeLengths@{reader.BitPosition}");
        if (Trace) Log.Add($"  normal numCodeLengths={numCodeLengths}");
        if (numCodeLengths > 19) { Error = Vp8lDecodeError.InvalidData; return null; }
        ReadOnlySpan<int> order = [17, 18, 0, 1, 2, 3, 4, 5, 16, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15];
        var codeLengthLengths = new byte[19];
        for (var i = 0; i < numCodeLengths; i++) codeLengthLengths[order[i]] = (byte)reader.ReadBits(3);

        if (Trace)
        {
            var clc = new List<string>();
            for (var i = 0; i < 19; i++) if (codeLengthLengths[i] != 0) clc.Add($"{i}:{codeLengthLengths[i]}");
            Log.Add($"  clc {string.Join(",", clc)}");
        }

        var codeLengthCode = Vp8lHuffman.Build(codeLengthLengths);
        if (codeLengthCode is null) { Error = Vp8lDecodeError.InvalidData; return null; }

        var maxSymbol = alphabetSize;
        if (reader.ReadBit() != 0)
        {
            var lengthNbits = 2 + 2 * reader.ReadBits(3);
            if (Trace) Log.Add($"  after lengthNbits@{reader.BitPosition}");
            maxSymbol = 2 + reader.ReadBits(lengthNbits);
            if (Trace) Log.Add($"  normal maxSymbol={maxSymbol}");
            if (maxSymbol > alphabetSize) { Error = Vp8lDecodeError.InvalidData; return null; }
        }

        // max_symbol 限制的是「还能读多少个码」：重复码只算一个码，被它展开的槽位可以越过 max_symbol
        var symbol = 0;
        var previousNonZero = 8;
        var codesLeft = maxSymbol;
        while (symbol < alphabetSize && codesLeft > 0)
        {
            codesLeft--;
            var code = codeLengthCode.Decode(ref reader);
            if (Trace && symbol < 12) Log.Add($"  len[{symbol}]={code}");
            if (code < 16)
            {
                lengths[symbol++] = (byte)code;
                if (code != 0) previousNonZero = code;
            }
            else
            {
                var repeat = code switch
                {
                    16 => 3 + reader.ReadBits(2),
                    17 => 3 + reader.ReadBits(3),
                    _ => 11 + reader.ReadBits(7),
                };
                if (symbol + repeat > alphabetSize) { Error = Vp8lDecodeError.InvalidData; return null; }
                var value = code == 16 ? previousNonZero : 0;
                for (var i = 0; i < repeat; i++) lengths[symbol++] = (byte)value;
            }
        }

        if (Trace)
        {
            var nz = new List<string>();
            for (var i = 0; i < lengths.Length && nz.Count < 12; i++) if (lengths[i] != 0) nz.Add($"{i}:{lengths[i]}");
            Log.Add($"  lengths {string.Join(",", nz)}");
        }

        return Vp8lHuffman.Build(lengths);
    }

    private static int ReadPrefixValue(ref Vp8lBitReader reader, int prefixCode)
    {
        if (prefixCode < 4) return prefixCode + 1;
        var extraBits = (prefixCode - 2) >> 1;
        var offset = (2 + (prefixCode & 1)) << extraBits;
        return offset + reader.ReadBits(extraBits) + 1;
    }

}
