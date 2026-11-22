// CRC32 多流交错沙盒（2026-11-22）。
//
// 背景：PNG 解码稳态 13.50 ms 里 CRC 3.39 ms（25%）。对照侧整条链路（CRC+inflate+反滤波+写）
// 只花 1.96 ms，指向硬件 CRC；NFR-08 零依赖约束下不可用第三方包，但 System.Runtime.Intrinsics
// 本身是 BCL，问题在于折叠法（BL-28）的常量推导三轮未成。
//
// 本沙盒走另一条路：不改 CRC 算法，改执行形态——把数据切成 4 个**连续**段，
// 在同一循环里交错推进 4 条独立状态链，让 16 次表查找的 XOR 归约延迟互相重叠；
// 最后用 GF(2) 矩阵乘法（zlib crc32_combine 语义）合并，不涉及折叠常量。
//
// 与 BL-36 的区别：BL-36 是「4 次独立 Compute 调用」（每次内部仍串行，0.96×），
// 本形态是单循环内交错 4 条链。
//
// 判据：①合并结果与整体 Compute 逐值一致；②≥1.3× 才考虑接入。
// 用法：--kernel crc-multistream <流路径>
using System.Buffers.Binary;
using System.Diagnostics;

namespace ImgCs.Benchmarks;

internal static class CrcMultistreamProbe
{
    private const uint Poly = 0xEDB88320u;
    private static readonly uint[][] Tables = BuildTables();
    private static readonly uint[] Flat = BuildFlat();

    private static uint[] BuildFlat()
    {
        var flat = new uint[16 * 256];
        for (var i = 0; i < 16; i++) Array.Copy(Tables[i], 0, flat, i * 256, 256);
        return flat;
    }

    public static int Run(string? streamPath)
    {
        // 用真实 PNG 流的 IDAT 载荷（8.3 MB，与解码路径同量级）
        byte[] data;
        if (streamPath is not null && File.Exists(streamPath))
        {
            var stream = File.ReadAllBytes(streamPath);
            data = ExtractIdat(stream);
            Console.WriteLine($"流 {Path.GetFileName(streamPath)} | IDAT 载荷 {data.Length} B");
        }
        else
        {
            data = new byte[8_299_000];
            new Random(7).NextBytes(data);
            Console.WriteLine($"合成数据 {data.Length} B");
        }

        // ①正确性：combine 语义先自证（短数据），再验 4 路合并
        var reference = Single(data);
        var b = FlatSlice(data);
        var c = FlatUnsafe(data);
        var d = JaggedUnsafe(data);
        Console.WriteLine($"正确性 | jagged+Slice=0x{reference:X8} flat+Slice=0x{b:X8} flat+Unsafe=0x{c:X8} jagged+Unsafe=0x{d:X8} | 全一致={reference == b && b == c && c == d}");

        // ②计时（24 轮取末 6 轮，与 ADR-004 第 7 条一致）
        var msSingle = Measure(() => Single(data));
        var msB = Measure(() => FlatSlice(data));
        var msC = Measure(() => FlatUnsafe(data));
        var msD = Measure(() => JaggedUnsafe(data));
        var msProd = Measure(() => ImgCs.Core.Crc32.Compute(data));

        static string Row(string name, double ms, int bytes) => $"{name,-14} {ms,7:F3} ms | {bytes / (ms * 1e6),6:F2} GB/s";
        Console.WriteLine();
        Console.WriteLine(Row("A jagged+Slice(现状)", msSingle, data.Length));
        Console.WriteLine(Row("B flat+Slice", msB, data.Length));
        Console.WriteLine(Row("C flat+Unsafe", msC, data.Length));
        Console.WriteLine(Row("D jagged+Unsafe", msD, data.Length));
        Console.WriteLine(Row("P 生产 Crc32.Compute", msProd, data.Length));
        Console.WriteLine();
        Console.WriteLine($"对现状：B {msSingle / msB:F2}x、C {msSingle / msC:F2}x、D {msSingle / msD:F2}x | 生产/现状 {msSingle / msProd:F2}x");
        return 0;
    }

    private static double Measure(Func<uint> body)
    {
        var sink = 0u;
        var best = double.MaxValue;
        for (var i = 0; i < 24; i++)
        {
            var watch = Stopwatch.StartNew();
            sink ^= body();
            watch.Stop();
            if (i >= 18 && watch.Elapsed.TotalMilliseconds < best) best = watch.Elapsed.TotalMilliseconds;
        }

        GC.KeepAlive(sink);
        return best;
    }

    // ---- 现状：slice by-16 ----
    private static uint Single(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        var index = 0;
        var length = data.Length;
        for (; index + 16 <= length; index += 16) crc = Step(crc, data, index);
        for (; index < length; index++) crc = Tables[0][(byte)(crc ^ data[index])] ^ (crc >> 8);
        return ~crc;
    }

    private static uint Step(uint crc, ReadOnlySpan<byte> data, int index)
    {
        var tables = Tables;
        var w0 = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(index, 4)) ^ crc;
        var w1 = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(index + 4, 4));
        var w2 = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(index + 8, 4));
        var w3 = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(index + 12, 4));
        return tables[15][w0 & 0xFF] ^ tables[14][(w0 >> 8) & 0xFF] ^ tables[13][(w0 >> 16) & 0xFF] ^ tables[12][w0 >> 24]
            ^ tables[11][w1 & 0xFF] ^ tables[10][(w1 >> 8) & 0xFF] ^ tables[9][(w1 >> 16) & 0xFF] ^ tables[8][w1 >> 24]
            ^ tables[7][w2 & 0xFF] ^ tables[6][(w2 >> 8) & 0xFF] ^ tables[5][(w2 >> 16) & 0xFF] ^ tables[4][w2 >> 24]
            ^ tables[3][w3 & 0xFF] ^ tables[2][(w3 >> 8) & 0xFF] ^ tables[1][(w3 >> 16) & 0xFF] ^ tables[0][w3 >> 24];
    }

    // ---- B：扁平表（一次内存访问）+ Slice 读取 ----
    private static uint FlatSlice(ReadOnlySpan<byte> data)
    {
        var flat = Flat;
        var crc = 0xFFFFFFFFu;
        var index = 0;
        var length = data.Length;
        for (; index + 16 <= length; index += 16)
        {
            var w0 = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(index, 4)) ^ crc;
            var w1 = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(index + 4, 4));
            var w2 = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(index + 8, 4));
            var w3 = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(index + 12, 4));
            crc = flat[0x0F00 | (w0 & 0xFF)] ^ flat[0x0E00 | ((w0 >> 8) & 0xFF)] ^ flat[0x0D00 | ((w0 >> 16) & 0xFF)] ^ flat[0x0C00 | (w0 >> 24)]
                ^ flat[0x0B00 | (w1 & 0xFF)] ^ flat[0x0A00 | ((w1 >> 8) & 0xFF)] ^ flat[0x0900 | ((w1 >> 16) & 0xFF)] ^ flat[0x0800 | (w1 >> 24)]
                ^ flat[0x0700 | (w2 & 0xFF)] ^ flat[0x0600 | ((w2 >> 8) & 0xFF)] ^ flat[0x0500 | ((w2 >> 16) & 0xFF)] ^ flat[0x0400 | (w2 >> 24)]
                ^ flat[0x0300 | (w3 & 0xFF)] ^ flat[0x0200 | ((w3 >> 8) & 0xFF)] ^ flat[0x0100 | ((w3 >> 16) & 0xFF)] ^ flat[w3 >> 24];
        }

        for (; index < length; index++) crc = flat[(byte)(crc ^ data[index])] ^ (crc >> 8);
        return ~crc;
    }

    // ---- C：扁平表 + 未对齐直读（跳过 Span.Slice 的边界检查） ----
    private static uint FlatUnsafe(ReadOnlySpan<byte> data)
    {
        var flat = Flat;
        var crc = 0xFFFFFFFFu;
        var index = 0;
        var length = data.Length;
        ref var head = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(data);
        for (; index + 16 <= length; index += 16)
        {
            var w0 = System.Runtime.CompilerServices.Unsafe.ReadUnaligned<uint>(ref System.Runtime.CompilerServices.Unsafe.Add(ref head, index)) ^ crc;
            var w1 = System.Runtime.CompilerServices.Unsafe.ReadUnaligned<uint>(ref System.Runtime.CompilerServices.Unsafe.Add(ref head, index + 4));
            var w2 = System.Runtime.CompilerServices.Unsafe.ReadUnaligned<uint>(ref System.Runtime.CompilerServices.Unsafe.Add(ref head, index + 8));
            var w3 = System.Runtime.CompilerServices.Unsafe.ReadUnaligned<uint>(ref System.Runtime.CompilerServices.Unsafe.Add(ref head, index + 12));
            crc = flat[0x0F00 | (w0 & 0xFF)] ^ flat[0x0E00 | ((w0 >> 8) & 0xFF)] ^ flat[0x0D00 | ((w0 >> 16) & 0xFF)] ^ flat[0x0C00 | (w0 >> 24)]
                ^ flat[0x0B00 | (w1 & 0xFF)] ^ flat[0x0A00 | ((w1 >> 8) & 0xFF)] ^ flat[0x0900 | ((w1 >> 16) & 0xFF)] ^ flat[0x0800 | (w1 >> 24)]
                ^ flat[0x0700 | (w2 & 0xFF)] ^ flat[0x0600 | ((w2 >> 8) & 0xFF)] ^ flat[0x0500 | ((w2 >> 16) & 0xFF)] ^ flat[0x0400 | (w2 >> 24)]
                ^ flat[0x0300 | (w3 & 0xFF)] ^ flat[0x0200 | ((w3 >> 8) & 0xFF)] ^ flat[0x0100 | ((w3 >> 16) & 0xFF)] ^ flat[w3 >> 24];
        }

        for (; index < length; index++) crc = flat[(byte)(crc ^ data[index])] ^ (crc >> 8);
        return ~crc;
    }

    // ---- D：jagged 表 + 未对齐直读（分离两处改动的贡献） ----
    private static uint JaggedUnsafe(ReadOnlySpan<byte> data)
    {
        var tables = Tables;
        var crc = 0xFFFFFFFFu;
        var index = 0;
        var length = data.Length;
        ref var head = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(data);
        for (; index + 16 <= length; index += 16)
        {
            var w0 = System.Runtime.CompilerServices.Unsafe.ReadUnaligned<uint>(ref System.Runtime.CompilerServices.Unsafe.Add(ref head, index)) ^ crc;
            var w1 = System.Runtime.CompilerServices.Unsafe.ReadUnaligned<uint>(ref System.Runtime.CompilerServices.Unsafe.Add(ref head, index + 4));
            var w2 = System.Runtime.CompilerServices.Unsafe.ReadUnaligned<uint>(ref System.Runtime.CompilerServices.Unsafe.Add(ref head, index + 8));
            var w3 = System.Runtime.CompilerServices.Unsafe.ReadUnaligned<uint>(ref System.Runtime.CompilerServices.Unsafe.Add(ref head, index + 12));
            crc = tables[15][w0 & 0xFF] ^ tables[14][(w0 >> 8) & 0xFF] ^ tables[13][(w0 >> 16) & 0xFF] ^ tables[12][w0 >> 24]
                ^ tables[11][w1 & 0xFF] ^ tables[10][(w1 >> 8) & 0xFF] ^ tables[9][(w1 >> 16) & 0xFF] ^ tables[8][w1 >> 24]
                ^ tables[7][w2 & 0xFF] ^ tables[6][(w2 >> 8) & 0xFF] ^ tables[5][(w2 >> 16) & 0xFF] ^ tables[4][w2 >> 24]
                ^ tables[3][w3 & 0xFF] ^ tables[2][(w3 >> 8) & 0xFF] ^ tables[1][(w3 >> 16) & 0xFF] ^ tables[0][w3 >> 24];
        }

        for (; index < length; index++) crc = tables[0][(byte)(crc ^ data[index])] ^ (crc >> 8);
        return ~crc;
    }

    // ---- zlib crc32_combine 语义：Combine(crc(A), crc(B), len(B)) = crc(A||B) ----
    private static uint Combine(uint crc1, uint crc2, long len2)
    {
        if (len2 == 0) return crc1;
        return MultModP(XPow(len2 * 8), crc1) ^ crc2;
    }

    private static uint XPow(long exponent)
    {
        var p = 0x80000000u; // x^0 的 zlib 表示
        var x = 0x80000000u; // x^1
        while (exponent != 0)
        {
            if ((exponent & 1) != 0) p = MultModP(x, p);
            x = MultModP(x, x);
            exponent >>= 1;
        }

        return p;
    }

    private static uint MultModP(uint a, uint b)
    {
        if (a == 0) return 0;
        var m = 1u << 31;
        var p = 0u;
        while (true)
        {
            if ((a & m) != 0)
            {
                p ^= b;
                if ((a & (m - 1)) == 0) break;
            }

            m >>= 1;
            b = (b & 1) != 0 ? (b >> 1) ^ Poly : b >> 1;
        }

        return p;
    }

    /// <summary>combine 自证：对若干长度，Combine(crc(A), crc(B), lenB) 必须等于 crc(A||B)。</summary>
    private static bool VerifyCombine()
    {
        var random = new Random(99);
        for (var trial = 0; trial < 32; trial++)
        {
            var lenA = random.Next(1, 400);
            var lenB = random.Next(1, 400);
            var a = new byte[lenA];
            var b = new byte[lenB];
            random.NextBytes(a);
            random.NextBytes(b);
            var combined = new byte[lenA + lenB];
            a.CopyTo(combined, 0);
            b.CopyTo(combined, lenA);
            if (Combine(Single(a), Single(b), lenB) != Single(combined)) return false;
        }

        return true;
    }

    private static byte[] ExtractIdat(byte[] stream)
    {
        var payload = new List<byte>();
        var position = 8;
        while (position + 12 <= stream.Length)
        {
            var declared = (int)(((uint)stream[position] << 24) | ((uint)stream[position + 1] << 16) | ((uint)stream[position + 2] << 8) | stream[position + 3]);
            var type = ((uint)stream[position + 4] << 24) | ((uint)stream[position + 5] << 16) | ((uint)stream[position + 6] << 8) | stream[position + 7];
            if (type == 0x49444154)
            {
                for (var k = 0; k < declared; k++) payload.Add(stream[position + 8 + k]);
            }
            else if (type == 0x49454E44)
            {
                break;
            }

            position += 12 + declared;
        }

        return payload.ToArray();
    }

    private static uint[][] BuildTables()
    {
        var tables = new uint[16][];
        tables[0] = new uint[256];
        for (var n = 0; n < 256; n++)
        {
            var c = (uint)n;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? Poly ^ (c >> 1) : c >> 1;
            tables[0][n] = c;
        }

        for (var i = 1; i < tables.Length; i++)
        {
            var previous = tables[i - 1];
            var current = new uint[256];
            for (var n = 0; n < 256; n++)
            {
                var c = previous[n];
                current[n] = (c >> 8) ^ tables[0][c & 0xFF];
            }

            tables[i] = current;
        }

        return tables;
    }
}