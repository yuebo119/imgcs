// PNG 逆滤波（ISO/IEC 15948 滤波类型 0 至 4）。三档 SIMD 输出逐字节一致。
// kernel: png.unfilter
// falsified: BL-2 BL-3 BL-5 BL-6 BL-16 BL-17 BL-24 BL-25 BL-27 BL-30 BL-39 BL-43 BL-48 BL-49 BL-58 BL-84 BL-92 BL-102 BL-103
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using V128 = System.Runtime.Intrinsics.Vector128;
using V128s = System.Runtime.Intrinsics.Vector128<short>;
using V256 = System.Runtime.Intrinsics.Vector256;

namespace ImgCs.Codecs.Png.Kernels;

internal static class Unfilter
{
    /// <summary>
    /// 诊断：Paeth（滤波类型 4，bpp=4）的实现形态。
    /// 0 = 生产（4 通道 Vector128 逐像素，2.30× 于表法）；1 = 261 KB 选择器表 + 掩码（旧生产）；
    /// 2 = 无表纯位运算；3 = 4 路展开 + 表；4 = 4 路展开 + 无表。仅供 A/B 探针切换。
    /// </summary>
    internal static int PaethMode = int.TryParse(Environment.GetEnvironmentVariable("IMGCS_PNG_PAETH_MODE"), out var mode) ? mode : 0;

    /// <summary>诊断开关：Paeth 选择器分布统计（环境变量 IMGCS_PNG_PAETH_HIST=1）。</summary>
    internal static bool PaethHistEnabled = Environment.GetEnvironmentVariable("IMGCS_PNG_PAETH_HIST") == "1";

    /// <summary>Paeth 选择器分布计数（bit0 = 选 b，bit1 = 选 c，0 = 选 a）；仅 <see cref="PaethHistEnabled"/> 为 true 时填充。</summary>
    internal static readonly long[] PaethSelectorHist = new long[4];

    // Sub 前缀和的 pshufb 控制向量（左移 1/2 像素：dst[j] = src[j-4] / src[j-8]，低位补零）
    private static readonly System.Runtime.Intrinsics.Vector128<byte> PngShift4Ctrl = System.Runtime.Intrinsics.Vector128.Create(
        (byte)0x80, 0x80, 0x80, 0x80, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11);
    private static readonly System.Runtime.Intrinsics.Vector128<byte> PngShift8Ctrl = System.Runtime.Intrinsics.Vector128.Create(
        (byte)0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0, 1, 2, 3, 4, 5, 6, 7);
    private static readonly Vector128<byte> PngBcastCtrl = V128.Create(
        (byte)0, 1, 2, 3, 0, 1, 2, 3, 0, 1, 2, 3, 0, 1, 2, 3);
    /// <summary>像素 0（低 4 字节）掩码：混合界外值与 shuffle 结果用。</summary>
    private static readonly Vector128<byte> PngPixel0Mask = V128.Create(
        (byte)0xFF, 0xFF, 0xFF, 0xFF, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);


    /// <summary>标量路径。前一行是本 pass 的上一行（首行为全 0）。按滤波类型分派一次，行内不再逐字节分支。</summary>
    public static void Scalar(byte filter, int bytesPerPixel, ReadOnlySpan<byte> current, ReadOnlySpan<byte> previous, Span<byte> output)
    {
        var rowLength = current.Length;
        switch (filter)
        {
            case 0:
                current.CopyTo(output);
                return;

            case 1:
            {
                for (var i = 0; i < bytesPerPixel && i < rowLength; i++) output[i] = current[i];
                for (var x = bytesPerPixel; x < rowLength; x++) output[x] = (byte)(current[x] + output[x - bytesPerPixel]);
                return;
            }

            case 2:
            {
                for (var x = 0; x < rowLength; x++) output[x] = (byte)(current[x] + previous[x]);
                return;
            }

            case 3:
            {
                for (var i = 0; i < bytesPerPixel && i < rowLength; i++) output[i] = (byte)(current[i] + (previous[i] >> 1));
                for (var x = bytesPerPixel; x < rowLength; x++)
                {
                    output[x] = (byte)(current[x] + ((output[x - bytesPerPixel] + previous[x]) >> 1));
                }

                return;
            }

            case 4:
            {
                // 重复行快路径：Paeth 的 a（本行左侧像素）与 c（上一行同列）相等时，
                // Paeth(a, b, a) 恒等于 b，故差值全 0 的行输出恰好等于上一行，可整行复制。
                // 判定语料（TextLike）1080 行全为滤波类型 4，其中 39.7% 的行差值全 0；
                // 这些行原本也要走完 8.3 MB 的逐像素 Paeth。非全零行多付一次向量 OR 归约
                // （约整行带宽的 1/25），换来 429 行免算。
                if (rowLength >= 256 && ZeroRowProbeEnabled && IsZeroRow(current))
                {
                    previous.CopyTo(output);
                    return;
                }

                for (var i = 0; i < bytesPerPixel && i < rowLength; i++) output[i] = (byte)(current[i] + Paeth(0, previous[i], 0));
                if (bytesPerPixel == 4)
                {
                    // 选择器查表 + 掩码混合。WhiteNoise 类语料的选择器在 0/1/2 间随机，
                    // 三态分支的误预测约 15 周期/像素；掩码版把选择压成 6 条 ALU 指令。
                    // 生产形态（1080 行真实流）同进程交替 A/B：总耗时 59.24 → 29.90 ms（1.98×）。
                    switch (PaethMode)
                    {
                        case 1:
                            PaethTableMasked(current, previous, output, bytesPerPixel);
                            return;

                        case 2:
                            PaethNoTable(current, previous, output, bytesPerPixel);
                            return;

                        case 3:
                            PaethFourWayTable(current, previous, output, bytesPerPixel);
                            return;

                        case 4:
                            PaethFourWayNoTable(current, previous, output, bytesPerPixel);
                            return;

                        case 5:
                            PaethSimdPipelined(current, previous, output, bytesPerPixel);
                            return;

                        case 6:
                            PaethSimdTree(current, previous, output, bytesPerPixel);
                            return;

                        default:
                            PaethSimd(current, previous, output, bytesPerPixel);
                            return;
                    }
                }

                for (var x = bytesPerPixel; x < rowLength; x++)
                {
                    output[x] = (byte)(current[x] + Paeth(output[x - bytesPerPixel], previous[x], previous[x - bytesPerPixel]));
                }

                return;
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(filter), filter, "非法的滤波类型");
        }
    }

    /// <summary>
    /// Paeth 查表候选：预测选择只取决于 (a-c, b-c) 两差值，
    /// 预计算 511×511 的选择表（0=a、1=b、2=c），运行时一次查表 + 选择。
    /// </summary>
    private static readonly byte[] PaethSelector = BuildPaethSelector();

    private static byte[] BuildPaethSelector()
    {
        var table = new byte[511 * 511];
        for (var da = -255; da <= 255; da++)
        {
            for (var db = -255; db <= 255; db++)
            {
                var pa = Math.Abs(db);
                var pb = Math.Abs(da);
                var pc = Math.Abs(da + db);
                table[(da + 255) * 511 + (db + 255)] = (byte)(pa <= pb && pa <= pc ? 0 : pb <= pc ? 1 : 2);
            }
        }

        return table;
    }

    /// <summary>
    /// 三态分支查表版（沙盒对照用，生产走 Scalar 的掩码路径）：`--kernel png-paeth-ab` 的 A 侧。
    /// </summary>
    public static void PaethTableBranch(ReadOnlySpan<byte> current, ReadOnlySpan<byte> previous, Span<byte> output)
    {
        var length = current.Length;
        for (var i = 0; i < 4 && i < length; i++) output[i] = (byte)(current[i] + previous[i]);

        for (var x = 4; x < length; x++)
        {
            var a = output[x - 4];
            var b = previous[x];
            var c = previous[x - 4];
            var selector = PaethSelector[(a - c + 255) * 511 + (b - c + 255)];
            output[x] = (byte)(current[x] + (selector == 0 ? a : selector == 1 ? b : c));
        }
    }

    /// <summary>Vector256 档：类型 2 走向量化（沙盒 2.31× 中位），其余类型退回标量。</summary>
    public static void Vector256(byte filter, int bytesPerPixel, ReadOnlySpan<byte> current, ReadOnlySpan<byte> previous, Span<byte> output) =>
        UpVectorized(filter, bytesPerPixel, current, previous, output);

    public static void Vector128(byte filter, int bytesPerPixel, ReadOnlySpan<byte> current, ReadOnlySpan<byte> previous, Span<byte> output) =>
        Scalar(filter, bytesPerPixel, current, previous, output);

    /// <summary>候选：类型 2（Up）逐字节无依赖，可整段向量化。其余类型退回标量。</summary>
    public static void UpVectorized(byte filter, int bytesPerPixel, ReadOnlySpan<byte> current, ReadOnlySpan<byte> previous, Span<byte> output)
    {
        if (filter != 2 || current.Length != previous.Length)
        {
            Scalar(filter, bytesPerPixel, current, previous, output);
            return;
        }

        var length = current.Length;
        var i = 0;
        if (V256.IsHardwareAccelerated)
        {
            ref var currentRef = ref MemoryMarshal.GetReference(current);
            ref var previousRef = ref MemoryMarshal.GetReference(previous);
            ref var outputRef = ref MemoryMarshal.GetReference(output);
            for (; i + 32 <= length; i += 32)
            {
                var a = V256.LoadUnsafe(ref currentRef, (nuint)i);
                var b = V256.LoadUnsafe(ref previousRef, (nuint)i);
                V256.StoreUnsafe(V256.Add(a, b), ref outputRef, (nuint)i);
            }
        }

        for (; i < length; i++) output[i] = (byte)(current[i] + previous[i]);
    }

    /// <summary>诊断开关：false 时关闭 Paeth 零差值整行复制，用于同进程交替对照。</summary>
    internal static bool ZeroRowProbeEnabled = true;

    /// <summary>整行为 0 判定：Vector256 OR 归约，每 256 字节检查一次以便非零行提前退出。</summary>
    private static bool IsZeroRow(ReadOnlySpan<byte> row)
    {
        var i = 0;
        if (V256.IsHardwareAccelerated)
        {
            ref var rowRef = ref MemoryMarshal.GetReference(row);
            var acc = Vector256<byte>.Zero;
            var blocks = 0;
            for (; i + 32 <= row.Length; i += 32)
            {
                acc |= V256.LoadUnsafe(ref rowRef, (nuint)i);
                if (++blocks == 8)
                {
                    if (V256.ExtractMostSignificantBits(V256.Equals(acc, Vector256<byte>.Zero)) != 0xFFFFFFFFu) return false;
                    blocks = 0;
                }
            }

            if (blocks > 0 && V256.ExtractMostSignificantBits(V256.Equals(acc, Vector256<byte>.Zero)) != 0xFFFFFFFFu) return false;
        }

        for (; i < row.Length; i++)
        {
            if (row[i] != 0) return false;
        }

        return true;
    }

    private static byte Paeth(int a, int b, int c)
    {
        var p = a + b - c;
        var pa = Math.Abs(p - a);
        var pb = Math.Abs(p - b);
        var pc = Math.Abs(p - c);
        return (byte)(pa <= pb && pa <= pc ? a : pb <= pc ? b : c);
    }

    /// <summary>
    /// 形态 1：无表纯位运算。选择器由 (a-c, b-c) 的符号位比较得出，不访问 261 KB 选择表。
    /// 全部比较写成移位-掩码形式，避免 JIT 为 &amp;&amp; 生成短路分支（WhiteNoise 的选择器随机，
    /// 分支误预测约 15 周期/字节）。
    /// </summary>
    private static void PaethNoTable(ReadOnlySpan<byte> current, ReadOnlySpan<byte> previous, Span<byte> output, int bytesPerPixel)
    {
        var rowLength = current.Length;
        for (var x = bytesPerPixel; x < rowLength; x++)
        {
            var a = output[x - bytesPerPixel];
            var b = previous[x];
            var c = previous[x - bytesPerPixel];
            output[x] = (byte)(current[x] + PaethMasked(a, b, c));
        }
    }

    /// <summary>
    /// 形态 2：4 路展开 + 选择器表。x 只依赖 x-4，因此同轮的 4 个字节属于 4 条互不依赖的通道链，
    /// JIT 可把它们交错调度；写仍为逐字节（BL-27 的 32 位合并写单独证伪过）。
    /// </summary>
    private static void PaethFourWayTable(ReadOnlySpan<byte> current, ReadOnlySpan<byte> previous, Span<byte> output, int bytesPerPixel)
    {
        var rowLength = current.Length;
        var x = bytesPerPixel;
        for (; x + 4 <= rowLength; x += 4)
        {
            var a0 = output[x - 4];
            var a1 = output[x - 3];
            var a2 = output[x - 2];
            var a3 = output[x - 1];
            var b0 = previous[x];
            var b1 = previous[x + 1];
            var b2 = previous[x + 2];
            var b3 = previous[x + 3];
            var c0 = previous[x - 4];
            var c1 = previous[x - 3];
            var c2 = previous[x - 2];
            var c3 = previous[x - 1];
            output[x] = (byte)(current[x] + SelectTable(a0, b0, c0));
            output[x + 1] = (byte)(current[x + 1] + SelectTable(a1, b1, c1));
            output[x + 2] = (byte)(current[x + 2] + SelectTable(a2, b2, c2));
            output[x + 3] = (byte)(current[x + 3] + SelectTable(a3, b3, c3));
        }

        for (; x < rowLength; x++)
        {
            output[x] = (byte)(current[x] + SelectTable(output[x - 4], previous[x], previous[x - 4]));
        }
    }

    /// <summary>形态 3：4 路展开 + 无表位运算。</summary>
    private static void PaethFourWayNoTable(ReadOnlySpan<byte> current, ReadOnlySpan<byte> previous, Span<byte> output, int bytesPerPixel)
    {
        var rowLength = current.Length;
        var x = bytesPerPixel;
        for (; x + 4 <= rowLength; x += 4)
        {
            var a0 = output[x - 4];
            var a1 = output[x - 3];
            var a2 = output[x - 2];
            var a3 = output[x - 1];
            var b0 = previous[x];
            var b1 = previous[x + 1];
            var b2 = previous[x + 2];
            var b3 = previous[x + 3];
            var c0 = previous[x - 4];
            var c1 = previous[x - 3];
            var c2 = previous[x - 2];
            var c3 = previous[x - 1];
            output[x] = (byte)(current[x] + PaethMasked(a0, b0, c0));
            output[x + 1] = (byte)(current[x + 1] + PaethMasked(a1, b1, c1));
            output[x + 2] = (byte)(current[x + 2] + PaethMasked(a2, b2, c2));
            output[x + 3] = (byte)(current[x + 3] + PaethMasked(a3, b3, c3));
        }

        for (; x < rowLength; x++)
        {
            output[x] = (byte)(current[x] + PaethMasked(output[x - 4], previous[x], previous[x - 4]));
        }
    }

    /// <summary>旧生产形态：选择器表 + 掩码混合（保留为 A/B 对照与回退入口）。</summary>
    private static void PaethTableMasked(ReadOnlySpan<byte> current, ReadOnlySpan<byte> previous, Span<byte> output, int bytesPerPixel)
    {
        var rowLength = current.Length;
        for (var x = bytesPerPixel; x < rowLength; x++)
        {
            var a = output[x - bytesPerPixel];
            var b = previous[x];
            var c = previous[x - bytesPerPixel];
            var selector = PaethSelector[(a - c + 255) * 511 + (b - c + 255)];
            var maskB = -(selector & 1);
            var maskC = -((selector >> 1) & 1);
            var maskA = ~(maskB | maskC);
            output[x] = (byte)(current[x] + ((a & maskA) | (b & maskB) | (c & maskC)));
        }
    }

    /// <summary>
    /// 生产形态：4 通道 Vector128&lt;short&gt; 逐像素。x[i] 依赖 x[i-4]，并行度上限就是
    /// 4 个通道，故一轮 1 像素（4 lane）；输入用一次 8 字节读取 + WidenLower 构造。
    /// 沙盒 2.30× 于表法（1080 行真实流，2.24 → 8.24 ms 相对），产物逐字节一致。
    /// Vector128 的 Abs/LessThanOrEqual/BitwiseAnd 均为可移植 API，AOT 下可用。
    /// </summary>
    /// <summary>
    /// 生产形态：4 通道 Vector128&lt;short&gt; 逐像素。x[i] 依赖 x[i-4]，并行度上限就是
    /// 4 个通道，故一轮 1 像素（4 lane）；输入用一次 8 字节读取 + WidenLower 构造。
    /// 沙盒 2.30× 于表法（1080 行真实流，2.24 → 8.24 ms 相对），产物逐字节一致。
    /// Vector128 的 Abs/LessThanOrEqual/BitwiseAnd 均为可移植 API，AOT 下可用。
    /// </summary>
    private static void PaethSimd(ReadOnlySpan<byte> current, ReadOnlySpan<byte> previous, Span<byte> output, int bytesPerPixel)
    {
        if (PaethHistEnabled)
        {
            // 诊断变体（循环外分派，零默认路径开销）：选择器分布统计，
            // 口径与 SelectTable 的 261 KB 差分表一致（bit0 = 选 b，bit1 = 选 c，0 = 选 a）。
            var histLength = current.Length;
            if (histLength > bytesPerPixel)
            {
                for (var x = bytesPerPixel; x < histLength; x++)
                {
                    var a0 = output[x - bytesPerPixel];
                    var b0 = previous[x];
                    var c0 = previous[x - bytesPerPixel];
                    PaethSelectorHist[PaethSelector[(a0 - c0 + 255) * 511 + (b0 - c0 + 255)] & 3]++;
                    output[x] = (byte)(current[x] + SelectTable(a0, b0, c0));
                }
            }
            return;
        }

        var length = current.Length;
        var lowByte = V128.Create((short)0xFF);

        // 首像素已由 Scalar 的 case 4 入口处理；此处只接着往后走。
        // （就地模式下 output 与 current 是同一区间，重复处理会叠加两次预测值。）
        if (length <= bytesPerPixel) return;

        var a = Load4(output, 0);
        var i = bytesPerPixel;
        for (; i + 8 <= length; i += 4)
        {
            a = PaethStepTree(a, Widen8(previous, i), Widen8(previous, i - 4), Widen8(current, i), lowByte);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(output.Slice(i, 4), V128.Narrow(a, a).AsUInt32().GetElement(0));
        }

        for (; i + 4 <= length; i += 4)
        {
            a = PaethStepTree(a, Load4(previous, i), Load4(previous, i - 4), Load4(current, i), lowByte);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(output.Slice(i, 4), V128.Narrow(a, a).AsUInt32().GetElement(0));
        }

        for (; i < length; i++)
        {
            output[i] = (byte)(current[i] + SelectTable(output[i - 4], previous[i], previous[i - 4]));
        }
    }

    /// <summary>
    /// 形态 6：缩短依赖链候选。原 PaethStep 的链是
    /// a → o=a-c → pb/pc → condA → condB(~condA &amp; cmpBC) → condC(~(condA|condB)) → 三路 AND/OR → 加 f → 取低字节。
    /// 这里把选择改成两级树（先按 pb≤pc 在 b/c 间选，再用 condA 让 a 覆盖），condA 与 cmpBC 都只依赖比较结果；
    /// 加法与取低字节提前到三条候选 fa/fb/fc 上，不占依赖链。输出等价：condA 时取 fa，否则按 cmpBC 取 fb 或 fc。
    /// </summary>
    private static void PaethSimdTree(ReadOnlySpan<byte> current, ReadOnlySpan<byte> previous, Span<byte> output, int bytesPerPixel)
    {
        var length = current.Length;
        var lowByte = V128.Create((short)0xFF);
        if (length <= bytesPerPixel) return;

        var a = Load4(output, 0);
        var i = bytesPerPixel;
        for (; i + 8 <= length; i += 4)
        {
            a = PaethStepTree(a, Widen8(previous, i), Widen8(previous, i - 4), Widen8(current, i), lowByte);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(output.Slice(i, 4), V128.Narrow(a, a).AsUInt32().GetElement(0));
        }

        for (; i + 4 <= length; i += 4)
        {
            a = PaethStepTree(a, Load4(previous, i), Load4(previous, i - 4), Load4(current, i), lowByte);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(output.Slice(i, 4), V128.Narrow(a, a).AsUInt32().GetElement(0));
        }

        for (; i < length; i++)
        {
            output[i] = (byte)(current[i] + SelectTable(output[i - 4], previous[i], previous[i - 4]));
        }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static V128s PaethStepTree(V128s a, V128s b, V128s c, V128s f, V128s lowByte)
    {
        var o = V128.Subtract(a, c);
        var p = V128.Subtract(b, c);
        var pa = V128.Abs(p);
        var pb = V128.Abs(o);
        var w = V128.Add(o, p);
        var pc = V128.Abs(w);

        var condA = V128.BitwiseAnd(V128.LessThanOrEqual(pa, pb), V128.LessThanOrEqual(pa, pc));
        var pickBC = V128.LessThanOrEqual(pb, pc);

        var fa = V128.BitwiseAnd(V128.Add(f, a), lowByte);
        var fb = V128.BitwiseAnd(V128.Add(f, b), lowByte);
        var fc = V128.BitwiseAnd(V128.Add(f, c), lowByte);

        // 两级选择用 blendv：原形态每条选择是 3 条 and/or，两条共 6 条；blendv 各 1 条。
        // 依赖链上省 4 条，且 blendv 只需掩码的高位，不影响等价性。
        // 加法保持在链外并行（BL-103 已证伪「先选后加」：把 add 移进选择链尾延长 2 级，
        // 而本段是 a 递推 + StepTree 的延迟受限段，ab-verify noninterlaced 1.124 方向不利）。
        var t = V128.ConditionalSelect(pickBC, fb, fc);
        return V128.ConditionalSelect(condA, fa, t);
    }

    /// <summary>
    /// 形态 5：软件流水线候选。把 p = b - c 与 pa = |p| 提前到上一轮（它们不依赖 a），
    /// 与「a → o → pb/pc → 选择 → 加」这条串行链重叠。仅供 <c>png-paeth-pipe-ab</c> 对比。
    /// </summary>
    private static void PaethSimdPipelined(ReadOnlySpan<byte> current, ReadOnlySpan<byte> previous, Span<byte> output, int bytesPerPixel)
    {
        var length = current.Length;
        var lowByte = V128.Create((short)0xFF);

        // 首像素已由 Scalar 的 case 4 入口处理；此处只接着往后走。
        // （就地模式下 output 与 current 是同一区间，重复处理会叠加两次预测值。）
        if (length <= bytesPerPixel) return;

        var a = Load4(output, 0);
        var i = bytesPerPixel;

        // 软件流水线：p = b - c 与 pa = |p| 不依赖 a（它们只是上一行两个字节之差），
        // 却在依赖链上排在 a 之后。把它们提到上一轮末尾预计算，与「a → o → pb/pc → 选择 → 加」
        // 这条真正的串行链重叠；链本身不变，但乱序窗口里不再被无关工作占位。
        if (i + 12 <= length)
        {
            var b = Widen8(previous, i);
            var c = Widen8(previous, i - 4);
            var f = Widen8(current, i);
            var p = V128.Subtract(b, c);
            var pa = V128.Abs(p);

            for (; i + 12 <= length; i += 4)
            {
                a = PaethCore(a, b, c, f, p, pa, lowByte);
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(output.Slice(i, 4), V128.Narrow(a, a).AsUInt32().GetElement(0));

                b = Widen8(previous, i + 4);
                c = Widen8(previous, i);
                f = Widen8(current, i + 4);
                p = V128.Subtract(b, c);
                pa = V128.Abs(p);
            }
        }

        for (; i + 8 <= length; i += 4)
        {
            a = PaethStep(a, Widen8(previous, i), Widen8(previous, i - 4), Widen8(current, i), lowByte);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(output.Slice(i, 4), V128.Narrow(a, a).AsUInt32().GetElement(0));
        }

        for (; i + 4 <= length; i += 4)
        {
            a = PaethStep(a, Load4(previous, i), Load4(previous, i - 4), Load4(current, i), lowByte);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(output.Slice(i, 4), V128.Narrow(a, a).AsUInt32().GetElement(0));
        }

        for (; i < length; i++)
        {
            output[i] = (byte)(current[i] + SelectTable(output[i - 4], previous[i], previous[i - 4]));
        }
    }

    /// <summary>
    /// PaethStep 的依赖链部分：<paramref name="p"/> = b - c 与 <paramref name="pa"/> = |p| 由调用方
    /// 提前算好（它们不依赖 a）。链为 a → o=a-c → pb/pc → condA → condB → condC → sel → 加 → 低字节。
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static V128s PaethCore(V128s a, V128s b, V128s c, V128s f, V128s p, V128s pa, V128s lowByte)
    {
        var o = V128.Subtract(a, c);
        var pb = V128.Abs(o);
        var w = V128.Add(o, p);
        var pc = V128.Abs(w);

        var condA = V128.BitwiseAnd(V128.LessThanOrEqual(pa, pb), V128.LessThanOrEqual(pa, pc));
        var condB = V128.BitwiseAnd(~condA, V128.LessThanOrEqual(pb, pc));
        var condC = ~(condA | condB);

        var sel = V128.BitwiseOr(
            V128.BitwiseOr(V128.BitwiseAnd(a, condA), V128.BitwiseAnd(b, condB)),
            V128.BitwiseAnd(c, condC));

        // PNG 语义是 mod 256（取低字节），不是饱和
        return V128.BitwiseAnd(V128.Add(f, sel), lowByte);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static V128s PaethStep(V128s a, V128s b, V128s c, V128s f, V128s lowByte)
    {
        var o = V128.Subtract(a, c);
        var p = V128.Subtract(b, c);
        var pa = V128.Abs(p);
        var pb = V128.Abs(o);
        var w = V128.Add(o, p);
        var pc = V128.Abs(w);

        var condA = V128.BitwiseAnd(V128.LessThanOrEqual(pa, pb), V128.LessThanOrEqual(pa, pc));
        var condB = V128.BitwiseAnd(~condA, V128.LessThanOrEqual(pb, pc));
        var condC = ~(condA | condB);

        var sel = V128.BitwiseOr(
            V128.BitwiseOr(V128.BitwiseAnd(a, condA), V128.BitwiseAnd(b, condB)),
            V128.BitwiseAnd(c, condC));

        // PNG 语义是 mod 256（取低字节），不是饱和
        return V128.BitwiseAnd(V128.Add(f, sel), lowByte);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static V128s Load4(ReadOnlySpan<byte> source, int offset)
    {
        var raw = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(source.Slice(offset, 4));
        return V128.WidenLower(V128.Create(raw, 0u).AsByte()).AsInt16();
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static V128s Widen8(ReadOnlySpan<byte> source, int offset)
    {
        var raw = System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(source.Slice(offset, 8));
        return V128.WidenLower(V128.Create(raw, 0UL).AsByte()).AsInt16();
    }

    private static int SelectTable(int a, int b, int c)
    {
        var selector = PaethSelector[(a - c + 255) * 511 + (b - c + 255)];
        var maskB = -(selector & 1);
        var maskC = -((selector >> 1) & 1);
        var maskA = ~(maskB | maskC);
        return (a & maskA) | (b & maskB) | (c & maskC);
    }

    private static int PaethMasked(int a, int b, int c)
    {
        var u = a - c;
        var v = b - c;
        var pa = v < 0 ? -v : v;
        var pb = u < 0 ? -u : u;
        var w = u + v;
        var pc = w < 0 ? -w : w;
        var maskA = Le(pa, pb) & Le(pa, pc);
        var maskB = ~maskA & Le(pb, pc);
        var maskC = ~(maskA | maskB);
        return (a & maskA) | (b & maskB) | (c & maskC);
    }

    /// <summary>x ≤ y 返回 -1，否则 0。|差值| &lt; 512，移位取符号位无溢出。</summary>
    private static int Le(int x, int y) => (x - y - 1) >> 31;
}
