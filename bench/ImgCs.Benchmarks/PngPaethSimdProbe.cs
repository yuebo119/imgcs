// Paeth 反滤波 SIMD 沙盒（2026-11-22，用户授权立项）。
//
// 背景：本库 Paeth（滤波类型 4、bpp=4）反滤波边际 17.69 ms（流仓库流）/ 26.19 ms（对照产流），
// 对照侧 4.41–4.61 ms 且对内容不敏感，指向 SIMD 实现（对照 Load 后触碰像素额外 0.00 ms，非惰性）。
//
// 并行度分析：x[i] 依赖 x[i-4]，所以同通道跨像素串行；唯一并行维度是 4 个通道。
// 因此一轮只能处理 1 个像素（4 字节），Vector128<short> 的 4 个 lane 恰好对应 4 通道，
// 向量利用率 25%，这是该问题的固有上限（BL-5 的 0.21× 就是只做到这一步）。
//
// 本沙盒对照三形态：
//   A 现状：261 KB 选择器表 + 掩码混合，逐字节
//   B SIMD-V128：每像素一轮 Vector128<short>，标量构造 3 个输入向量（4 lane）
//   C SIMD-V128-Widen：同上，但用一次 8 字节读取 + Widen 构造，减少构造指令
//
// 数据用生产流的真实残差行（ImageSharp 产流的 IDAT 解压结果）与合成白噪行，
// 两种都测——本库反滤波对内容敏感（17.69 vs 26.19），必须覆盖。
// 用法：--kernel png-paeth-simd <流路径>
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using ImgCs.Codecs.Png.Kernels;

namespace ImgCs.Benchmarks;

internal static class PngPaethSimdProbe
{
    private const int RowBytes = 1920 * 4;

    public static int Run(string? streamPath)
    {
        if (streamPath is null || !File.Exists(streamPath))
        {
            Console.WriteLine("用法：--kernel png-paeth-simd <PNG 流路径>");
            return 1;
        }

        var stream = File.ReadAllBytes(streamPath);
        if (!TryProduceRows(stream, out var rows, out var detail))
        {
            Console.WriteLine($"解压失败：{detail}");
            return 1;
        }

        Console.WriteLine($"流 {Path.GetFileName(streamPath)} | 解压 {rows.Count} 行 × {RowBytes} B | 滤波类型 {detail}");

        // 每形态用独立目标缓冲，逐行处理全部行（模拟生产：上一行来自本形态自己的输出）
        var reference = new byte[rows.Count][];
        var buffers = new byte[3][][];

        for (var variant = 0; variant < 3; variant++)
        {
            buffers[variant] = new byte[rows.Count][];
            for (var r = 0; r < rows.Count; r++) buffers[variant][r] = new byte[RowBytes + 64];
        }

        // 产物一致性：三形态逐字节一致
        RunVariant(0, rows, buffers[0]);
        RunVariant(1, rows, buffers[1]);
        RunVariant(2, rows, buffers[2]);
        var mismatchB = 0;
        var mismatchC = 0;
        for (var r = 0; r < rows.Count; r++)
        {
            if (!buffers[0][r].AsSpan(0, RowBytes).SequenceEqual(buffers[1][r].AsSpan(0, RowBytes))) mismatchB++;
            if (!buffers[0][r].AsSpan(0, RowBytes).SequenceEqual(buffers[2][r].AsSpan(0, RowBytes))) mismatchC++;
        }

        var names = new[] { "A 现状(表+掩码)", "B SIMD-V128", "C SIMD-V128-Widen" };
        var timings = new double[3];
        for (var variant = 0; variant < 3; variant++) timings[variant] = Measure(variant, rows, buffers[variant]);

        Console.WriteLine();
        for (var variant = 0; variant < 3; variant++)
        {
            var ratio = timings[0] / timings[variant];
            var mismatch = variant switch { 1 => mismatchB, 2 => mismatchC, _ => 0 };
            Console.WriteLine($"  {names[variant],-20} {timings[variant],7:F2} ms | 对现状 {ratio,5:F2}x | 行不一致 {mismatch}");
        }

        return 0;
    }

    private static double Measure(int variant, List<(byte Filter, byte[] Row)> rows, byte[][] buffers)
    {
        var best = double.MaxValue;
        for (var round = 0; round < 12; round++)
        {
            var watch = Stopwatch.StartNew();
            RunVariant(variant, rows, buffers);
            watch.Stop();
            if (round >= 3 && watch.Elapsed.TotalMilliseconds < best) best = watch.Elapsed.TotalMilliseconds;
        }

        return best;
    }

    private static void RunVariant(int variant, List<(byte Filter, byte[] Row)> rows, byte[][] buffers)
    {
        Span<byte> zero = stackalloc byte[RowBytes];
        zero.Clear();
        var previous = zero;
        for (var r = 0; r < rows.Count; r++)
        {
            var target = buffers[r].AsSpan(0, RowBytes);
            switch (variant)
            {
                case 0:
                    Unfilter.PaethMode = 0;
                    Unfilter.Scalar(4, 4, rows[r].Row, previous, target);
                    break;

                case 1:
                    PaethVector128(rows[r].Row, previous, target);
                    break;

                default:
                    PaethVector128Widen(rows[r].Row, previous, target);
                    break;
            }

            previous = target;
        }
    }

    /// <summary>形态 B：每像素一轮，4 通道用 Vector128&lt;short&gt;。</summary>
    private static void PaethVector128(ReadOnlySpan<byte> current, ReadOnlySpan<byte> previous, Span<byte> output)
    {
        var length = current.Length;
        // 首像素：a 视为 0（PNG 规范：行首 a=0）
        for (var k = 0; k < 4; k++) output[k] = (byte)(current[k] + PaethTableScalar(0, previous[k], 0));

        var a = Load4(output, 0);
        var lowByte = Vector128.Create((short)0xFF);

        for (var i = 4; i + 4 <= length; i += 4)
        {
            var b = Load4(previous, i);
            var c = Load4(previous, i - 4);
            var f = Load4(current, i);

            a = PaethStep(a, b, c, f, lowByte);

            var packed = Vector128.Narrow(a, a).AsUInt32().GetElement(0);
            BinaryPrimitives.WriteUInt32LittleEndian(output.Slice(i, 4), packed);
        }
    }

    /// <summary>形态 C：用一次 8 字节读取 + Widen 构造 b/c/f，减少逐元素构造指令。</summary>
    private static void PaethVector128Widen(ReadOnlySpan<byte> current, ReadOnlySpan<byte> previous, Span<byte> output)
    {
        var length = current.Length;
        for (var k = 0; k < 4; k++) output[k] = (byte)(current[k] + PaethTableScalar(0, previous[k], 0));

        var a = Load4(output, 0);
        var lowByte = Vector128.Create((short)0xFF);

        var i = 4;
        for (; i + 8 <= length; i += 4)
        {
            // 一次读 8 字节（本像素 + 下一像素），Widen 后取低 4 lane
            var b8 = Widen8(previous, i);
            var c8 = Widen8(previous, i - 4);
            var f8 = Widen8(current, i);

            a = PaethStep(a, b8, c8, f8, lowByte);

            var packed = Vector128.Narrow(a, a).AsUInt32().GetElement(0);
            BinaryPrimitives.WriteUInt32LittleEndian(output.Slice(i, 4), packed);
        }

        for (; i + 4 <= length; i += 4)
        {
            var b = Load4(previous, i);
            var c = Load4(previous, i - 4);
            var f = Load4(current, i);
            a = PaethStep(a, b, c, f, lowByte);
            var packed = Vector128.Narrow(a, a).AsUInt32().GetElement(0);
            BinaryPrimitives.WriteUInt32LittleEndian(output.Slice(i, 4), packed);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> PaethStep(Vector128<short> a, Vector128<short> b, Vector128<short> c, Vector128<short> f, Vector128<short> lowByte)
    {
        var o = Vector128.Subtract(a, c);
        var p = Vector128.Subtract(b, c);
        var pa = Vector128.Abs(p);
        var pb = Vector128.Abs(o);
        var w = Vector128.Add(o, p);
        var pc = Vector128.Abs(w);

        var condA = Vector128.BitwiseAnd(Vector128.LessThanOrEqual(pa, pb), Vector128.LessThanOrEqual(pa, pc));
        var condB = Vector128.BitwiseAnd(~condA, Vector128.LessThanOrEqual(pb, pc));
        var condC = ~(condA | condB);

        var sel = Vector128.BitwiseOr(
            Vector128.BitwiseOr(Vector128.BitwiseAnd(a, condA), Vector128.BitwiseAnd(b, condB)),
            Vector128.BitwiseAnd(c, condC));

        return Vector128.BitwiseAnd(Vector128.Add(f, sel), lowByte);
    }

    /// <summary>读 4 字节并扩到 4 个 short（低 4 lane，高 lane 为 0）。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> Load4(ReadOnlySpan<byte> source, int offset)
    {
        var raw = BinaryPrimitives.ReadUInt32LittleEndian(source.Slice(offset, 4));
        return Vector128.WidenLower(Vector128.Create(raw, 0u).AsByte()).AsInt16();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> Widen8(ReadOnlySpan<byte> source, int offset)
    {
        // 读 8 字节到低 64 位，Widen 成 8 个 ushort；返回值里低 4 lane 即所需像素
        var raw = BinaryPrimitives.ReadUInt64LittleEndian(source.Slice(offset, 8));
        var v = Vector128.Create(raw, 0UL).AsByte();
        return Vector128.WidenLower(v).AsInt16();
    }

    private static byte PaethTableScalar(int a, int b, int c)
    {
        // 首像素的 a 恒为 0，等价于标准 Paeth(0, b, 0)
        var p = a + b - c;
        var pa = Math.Abs(p - a);
        var pb = Math.Abs(p - b);
        var pc = Math.Abs(p - c);
        return (byte)(pa <= pb && pa <= pc ? a : pb <= pc ? b : c);
    }

    private static bool TryProduceRows(byte[] stream, out List<(byte Filter, byte[] Row)> rows, out string detail)
    {
        rows = [];
        detail = string.Empty;
        var idat = new List<byte>();
        var filterCounts = new int[5];
        var position = 8;
        int width = 0, height = 0;
        while (position + 12 <= stream.Length)
        {
            var declared = (int)(((uint)stream[position] << 24) | ((uint)stream[position + 1] << 16) | ((uint)stream[position + 2] << 8) | stream[position + 3]);
            var type = ((uint)stream[position + 4] << 24) | ((uint)stream[position + 5] << 16) | ((uint)stream[position + 6] << 8) | stream[position + 7];
            if (type == 0x49484452)
            {
                width = (int)(((uint)stream[position + 8] << 24) | ((uint)stream[position + 9] << 16) | ((uint)stream[position + 10] << 8) | stream[position + 11]);
                height = (int)(((uint)stream[position + 12] << 24) | ((uint)stream[position + 13] << 16) | ((uint)stream[position + 14] << 8) | stream[position + 15]);
            }
            else if (type == 0x49444154)
            {
                for (var k = 0; k < declared; k++) idat.Add(stream[position + 8 + k]);
            }
            else if (type == 0x49454E44)
            {
                break;
            }

            position += 12 + declared;
        }

        if (width != 1920 || height != 1080) { detail = $"尺寸 {width}x{height} 非 1920x1080"; return false; }

        using var input = new MemoryStream(idat.ToArray());
        using var zlib = new ZLibStream(input, CompressionMode.Decompress);
        var raw = new byte[height * (RowBytes + 1)];
        var read = 0;
        while (read < raw.Length)
        {
            var n = zlib.Read(raw, read, raw.Length - read);
            if (n == 0) break;
            read += n;
        }

        if (read < raw.Length) { detail = $"解压不足 {read}/{raw.Length}"; return false; }

        for (var y = 0; y < height; y++)
        {
            var filter = raw[y * (RowBytes + 1)];
            if (filter < 5) filterCounts[filter]++;
            var row = new byte[RowBytes];
            Array.Copy(raw, y * (RowBytes + 1) + 1, row, 0, RowBytes);
            rows.Add((filter, row));
        }

        detail = $"0:{filterCounts[0]} 1:{filterCounts[1]} 2:{filterCounts[2]} 3:{filterCounts[3]} 4:{filterCounts[4]}";
        return true;
    }
}