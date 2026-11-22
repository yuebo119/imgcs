// CRC32 冷内存形态对照探针（2026-11-22）。
//
// 背景：`--kernel crc32` 的 8 MB 测量是热内存（同一数组重复 21 次，第二次起全在 L3），
// 得 3.25 ms / 2.55 GB/s；而 PNG 真实解码流程里同一段是 10.30 ms / 0.79 GB/s，
// 差 3.2×。表 4 记「差来自缓存竞争」，但未分离出可动形态。
//
// 本探针复现冷态（每次测量前用独立大数组冲刷 L3），对照三种形态：
//   A 现状 slice-by-16（单串行依赖链，每 16 字节等一次内存延迟）
//   B A + 软件预取（提前 512 / 1024 字节）
//   C 4 路独立 CRC（段内仍串行，段间交错隐藏 miss 延迟）+ zlib 式 combine 合并
//
// 正确性：三种形态与逐字节参考全量对照，且对 10 组随机长度逐值核对。
// 用法：dotnet run -c Release --project bench/ImgCs.Benchmarks -- --kernel crc32-cold
using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics.X86;

namespace ImgCs.Benchmarks;

internal static class CrcColdProbe
{
    // 超过本机 L3 的冲刷缓冲；96 MB 顺序读约 5–8 ms，相对 8 MB 的被测工作量可接受。
    private const int FlushBytes = 96 << 20;

    private static uint[][] _tables = null!;

    public static int Run()
    {
        _tables = BuildTables();
        const int size = 8_299_611; // 与真实 IDAT 流（8.3 MB）同量级
        var data = new byte[size];
        new Random(7).NextBytes(data);
        var flushSource = new byte[FlushBytes];
        new Random(11).NextBytes(flushSource);

        // 1. 正确性：三种形态与逐字节版全量一致，另取 10 组非 16 整数倍长度
        var reference = Bytewise(data);
        var a = Slice16(data);
        var b1 = Slice16Prefetch(data, 512);
        var b2 = Slice16Prefetch(data, 1024);
        var c = Parallel4(data);
        Console.WriteLine($"正确性 | 8.3 MB 全量 | bytewise=0x{reference:X8} slice16=0x{a:X8} prefetch512=0x{b1:X8} prefetch1024=0x{b2:X8} parallel4=0x{c:X8} | 全一致={reference == a && a == b1 && b1 == b2 && b2 == c}");

        var lengthMismatch = 0;
        var lengthChecked = 0;
        for (var i = 0; i < 10; i++)
        {
            var len = 1000 + (i * 7919);
            var sample = new byte[len];
            new Random(100 + i).NextBytes(sample);
            var expected = Bytewise(sample);
            lengthChecked++;
            if (Slice16(sample) != expected || Slice16Prefetch(sample, 512) != expected || Parallel4(sample) != expected) lengthMismatch++;
        }

        Console.WriteLine($"正确性 | 随机长度 {lengthChecked} 组 | 不一致 {lengthMismatch} 组");

        // 2. 冷态计时（每形态预热 2 + 15 次，取最小值；冲刷在计时区外）
        var coldA = MeasureCold(() => Slice16(data), flushSource);
        var coldB1 = MeasureCold(() => Slice16Prefetch(data, 512), flushSource);
        var coldB2 = MeasureCold(() => Slice16Prefetch(data, 1024), flushSource);
        var coldC = MeasureCold(() => Parallel4(data), flushSource);

        // 3. 热态对照（不冲刷，确认冷态差确实来自内存层级）
        var hotA = MeasureHot(() => Slice16(data));
        var hotC = MeasureHot(() => Parallel4(data));

        static string Row(string name, double ms, double baseline) =>
            $"{name,-16} {ms,8:F3} ms | {size / (ms * 1e6),6:F2} GB/s | 对现状 {baseline / ms,6:F2}x";

        Console.WriteLine();
        Console.WriteLine("冷态（每次测量前冲刷 96 MB，取 15 次最小值）：");
        Console.WriteLine(Row("slice16（现状）", coldA, coldA));
        Console.WriteLine(Row("+ prefetch 512B", coldB1, coldA));
        Console.WriteLine(Row("+ prefetch 1024B", coldB2, coldA));
        Console.WriteLine(Row("parallel 4 段", coldC, coldA));
        Console.WriteLine();
        Console.WriteLine($"热态对照：slice16 {hotA:F3} ms | parallel4 {hotC:F3} ms | 冷/热比 现状 {coldA / hotA:F2}x、并行 {coldC / hotC:F2}x");
        return 0;
    }

    private static double MeasureCold(Func<uint> body, byte[] flushSource)
    {
        var sink = 0u;
        var best = long.MaxValue;
        for (var i = 0; i < 17; i++)
        {
            Flush(flushSource);
            var watch = Stopwatch.StartNew();
            sink ^= body();
            watch.Stop();
            if (i >= 2 && watch.ElapsedTicks < best) best = watch.ElapsedTicks;
        }

        GC.KeepAlive(sink);
        return best * 1000.0 / Stopwatch.Frequency;
    }

    private static double MeasureHot(Func<uint> body)
    {
        var sink = 0u;
        var best = long.MaxValue;
        for (var i = 0; i < 21; i++)
        {
            var watch = Stopwatch.StartNew();
            sink ^= body();
            watch.Stop();
            if (i >= 2 && watch.ElapsedTicks < best) best = watch.ElapsedTicks;
        }

        GC.KeepAlive(sink);
        return best * 1000.0 / Stopwatch.Frequency;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Flush(byte[] source)
    {
        var sum = 0;
        for (var i = 0; i < source.Length; i += 64) sum += source[i];
        GC.KeepAlive(sum);
    }

    // ---- A 现状：slice by-16，16 张表，每轮 16 字节推进一次串行依赖 ----
    private static uint Slice16(ReadOnlySpan<byte> data)
    {
        var tables = _tables;
        var crc = 0xFFFFFFFFu;
        var index = 0;
        var length = data.Length;
        for (; index + 16 <= length; index += 16)
        {
            var w0 = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(index, 4)) ^ crc;
            var w1 = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(index + 4, 4));
            var w2 = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(index + 8, 4));
            var w3 = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(index + 12, 4));
            crc = tables[15][w0 & 0xFF] ^ tables[14][(w0 >> 8) & 0xFF] ^ tables[13][(w0 >> 16) & 0xFF] ^ tables[12][w0 >> 24]
                ^ tables[11][w1 & 0xFF] ^ tables[10][(w1 >> 8) & 0xFF] ^ tables[9][(w1 >> 16) & 0xFF] ^ tables[8][w1 >> 24]
                ^ tables[7][w2 & 0xFF] ^ tables[6][(w2 >> 8) & 0xFF] ^ tables[5][(w2 >> 16) & 0xFF] ^ tables[4][w2 >> 24]
                ^ tables[3][w3 & 0xFF] ^ tables[2][(w3 >> 8) & 0xFF] ^ tables[1][(w3 >> 16) & 0xFF] ^ tables[0][w3 >> 24];
        }

        for (; index < length; index++) crc = _tables[0][(byte)(crc ^ data[index])] ^ (crc >> 8);
        return ~crc;
    }

    // ---- B：A + 软件预取（提前 distance 字节拉到 L1） ----
    private static uint Slice16Prefetch(ReadOnlySpan<byte> data, int distance)
    {
        var tables = _tables;
        var crc = 0xFFFFFFFFu;
        var index = 0;
        var length = data.Length;
        if (!Sse.IsSupported)
        {
            return Slice16(data);
        }

        unsafe
        {
            fixed (byte* basePtr = data)
            {
                for (; index + 16 <= length; index += 16)
                {
                    if (index + distance < length)
                    {
                        Sse.Prefetch0(basePtr + index + distance);
                    }

                    var w0 = *(uint*)(basePtr + index) ^ crc;
                    var w1 = *(uint*)(basePtr + index + 4);
                    var w2 = *(uint*)(basePtr + index + 8);
                    var w3 = *(uint*)(basePtr + index + 12);
                    crc = tables[15][w0 & 0xFF] ^ tables[14][(w0 >> 8) & 0xFF] ^ tables[13][(w0 >> 16) & 0xFF] ^ tables[12][w0 >> 24]
                        ^ tables[11][w1 & 0xFF] ^ tables[10][(w1 >> 8) & 0xFF] ^ tables[9][(w1 >> 16) & 0xFF] ^ tables[8][w1 >> 24]
                        ^ tables[7][w2 & 0xFF] ^ tables[6][(w2 >> 8) & 0xFF] ^ tables[5][(w2 >> 16) & 0xFF] ^ tables[4][w2 >> 24]
                        ^ tables[3][w3 & 0xFF] ^ tables[2][(w3 >> 8) & 0xFF] ^ tables[1][(w3 >> 16) & 0xFF] ^ tables[0][w3 >> 24];
                }
            }
        }

        for (; index < length; index++) crc = _tables[0][(byte)(crc ^ data[index])] ^ (crc >> 8);
        return ~crc;
    }

    // ---- C：4 段独立 CRC（每条链仍是 slice-by-16）+ zlib 式 combine 合并 ----
    private static uint Parallel4(ReadOnlySpan<byte> data)
    {
        var length = data.Length;
        if (length < 64)
        {
            return Slice16(data);
        }

        var segment = length / 4 & ~15; // 16 的整数倍，便于每段走主循环
        var c0 = Slice16Raw(data.Slice(0, segment));
        var c1 = Slice16Raw(data.Slice(segment, segment));
        var c2 = Slice16Raw(data.Slice(segment * 2, segment));
        var c3 = Slice16Raw(data.Slice(segment * 3, length - segment * 3));
        var crc = Combine(Combine(Combine(c0, c1, segment), c2, segment), c3, length - segment * 3);
        return crc;
    }

    /// <summary>段 CRC 原始值：init=0xFFFFFFFF，不做末尾取反（combine 的输入约定）。</summary>
    private static uint Slice16Raw(ReadOnlySpan<byte> data)
    {
        var tables = _tables;
        var crc = 0xFFFFFFFFu;
        var index = 0;
        var length = data.Length;
        for (; index + 16 <= length; index += 16)
        {
            var w0 = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(index, 4)) ^ crc;
            var w1 = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(index + 4, 4));
            var w2 = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(index + 8, 4));
            var w3 = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(index + 12, 4));
            crc = tables[15][w0 & 0xFF] ^ tables[14][(w0 >> 8) & 0xFF] ^ tables[13][(w0 >> 16) & 0xFF] ^ tables[12][w0 >> 24]
                ^ tables[11][w1 & 0xFF] ^ tables[10][(w1 >> 8) & 0xFF] ^ tables[9][(w1 >> 16) & 0xFF] ^ tables[8][w1 >> 24]
                ^ tables[7][w2 & 0xFF] ^ tables[6][(w2 >> 8) & 0xFF] ^ tables[5][(w2 >> 16) & 0xFF] ^ tables[4][w2 >> 24]
                ^ tables[3][w3 & 0xFF] ^ tables[2][(w3 >> 8) & 0xFF] ^ tables[1][(w3 >> 16) & 0xFF] ^ tables[0][w3 >> 24];
        }

        for (; index < length; index++) crc = tables[0][(byte)(crc ^ data[index])] ^ (crc >> 8);
        return crc;
    }

    private static uint Bytewise(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var value in data) crc = _tables[0][(byte)(crc ^ value)] ^ (crc >> 8);
        return ~crc;
    }

    // ---- zlib crc32_combine 的多项式乘法（GF(2)，只调用 O(段数) 次，成本可忽略） ----
    private const uint Poly = 0xEDB88320u;

    private static uint MultModP(uint a, uint b)
    {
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

    private static uint Combine(uint crc1, uint crc2, long len2)
    {
        if (len2 == 0) return crc1;
        // x^(8*len2) mod P
        long n = len2;
        var p = 0x80000000u;
        var x = p;
        while (n != 0)
        {
            if ((n & 1) != 0) p = MultModP(x, p);
            x = MultModP(x, x);
            n >>= 1;
        }

        return MultModP(p, crc1) ^ crc2;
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
