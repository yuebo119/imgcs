// CRC32 分块形态探针（2026-11-22）。
//
// 已定位事实：PNG 白噪流（1920×1080）的 IDAT 拆成 127 块 × 65535 B，
// 生产实现对每块调一次 Crc32.Compute，累计 10.39 ms；
// 而同样的 8.3 MB 字节如果一次连续算只要 2.90 ms。差异来自「每块一次调用」的固定开销。
//
// 本探针对同一份真实流对照三种形态：
//   S  现状：127 次独立 Compute（每次重新进入主循环、Tables 每轮间接寻址）
//   C  单函数内循环 127 段（一次进入，Tables 缓存到局部，段间只跳 4 字节 CRC 字段）
//   F  C + 扁平单表 uint[16*256]（消掉 jagged 二次解引用）
//
// 频率校准：每形态测量前先跑 300 ms 离线工作量，避免低频态把小块固定成本放大。
// 用法：--kernel crc-chunked <PNG 流路径>
using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace ImgCs.Benchmarks;

internal static class CrcChunkProbe
{
    private static uint[][] _tables = null!;
    private static uint[] _flat = null!;

    public static int Run(string? streamPath)
    {
        _tables = BuildTables();
        _flat = BuildFlat();
        if (streamPath is null || !File.Exists(streamPath))
        {
            Console.WriteLine("用法：--kernel crc-chunked <PNG 流路径>");
            return 1;
        }

        var stream = File.ReadAllBytes(streamPath);
        var chunks = FindIdatChunks(stream);
        long total = 0;
        foreach (var (_, len) in chunks) total += len + 4;
        Console.WriteLine($"流 {Path.GetFileName(streamPath)} | {stream.Length} B | IDAT {chunks.Count} 块 | CRC 覆盖 {total} B");

        // 正确性：三形态聚合结果一致（每块独立 CRC 后按 XOR 聚合，便于单值比较）
        var ss = ChunkedIndependent(stream, chunks);
        var cc = ChunkedCached(stream, chunks);
        var ff = ChunkedFlat(stream, chunks);
        Console.WriteLine($"正确性 | 独立调用 0x{ss:X8} | 单函数缓存表 0x{cc:X8} | 扁平表 0x{ff:X8} | 全一致={ss == cc && cc == ff}");

        Warmup();

        var ms = MeasureChunks(stream, chunks, 0);
        var mc = MeasureChunks(stream, chunks, 1);
        var mf = MeasureChunks(stream, chunks, 2);

        static string Row(string name, double ms, long bytes) => $"{name,-24} {ms,7:F3} ms | {bytes / (ms * 1e6),6:F2} GB/s";
        Console.WriteLine();
        Console.WriteLine(Row("S 127 次独立调用", ms, total));
        Console.WriteLine(Row("C 单函数循环 127 段", mc, total));
        Console.WriteLine(Row("F C + 扁平表", mf, total));
        Console.WriteLine();
        Console.WriteLine($"对现状：单函数循环 {ms / mc:F2}x、扁平表 {ms / mf:F2}x");
        return 0;
    }

    // ---- S：生产形态 —— 127 次独立 Compute（每块 init 0xFFFFFFFF、末尾取反） ----
    private static uint ChunkedIndependent(byte[] stream, List<(int Offset, int Length)> chunks)
    {
        var acc = 0u;
        for (var c = 0; c < chunks.Count; c++)
        {
            acc ^= ImgCs.Core.Crc32.Compute(stream.AsSpan(chunks[c].Offset + 4, chunks[c].Length + 4));
        }

        return acc;
    }

    // ---- C：单函数内循环 127 块，表缓存到局部 ----
    private static uint ChunkedCached(byte[] stream, List<(int Offset, int Length)> chunks)
    {
        var tables = _tables;
        var acc = 0u;
        for (var c = 0; c < chunks.Count; c++)
        {
            acc ^= Slice16Local(stream.AsSpan(chunks[c].Offset + 4, chunks[c].Length + 4), tables);
        }

        return acc;
    }

    // ---- F：C + 扁平单表（tables[i][b] → flat[(i << 8) | b]） ----
    private static uint ChunkedFlat(byte[] stream, List<(int Offset, int Length)> chunks)
    {
        var flat = _flat;
        var acc = 0u;
        for (var c = 0; c < chunks.Count; c++)
        {
            acc ^= Slice16Flat(stream.AsSpan(chunks[c].Offset + 4, chunks[c].Length + 4), flat);
        }

        return acc;
    }

    private static uint Slice16Local(ReadOnlySpan<byte> data, uint[][] tables)
    {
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
        return ~crc;
    }

    private static uint Slice16Flat(ReadOnlySpan<byte> data, uint[] flat)
    {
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

    private static double MeasureChunks(byte[] stream, List<(int Offset, int Length)> chunks, int kind)
    {
        var sink = 0u;
        var best = long.MaxValue;
        for (var i = 0; i < 25; i++)
        {
            Warmup();
            var watch = Stopwatch.StartNew();
            var value = kind switch
            {
                0 => ChunkedIndependent(stream, chunks),
                1 => ChunkedCached(stream, chunks),
                _ => ChunkedFlat(stream, chunks),
            };
            watch.Stop();
            sink ^= value;
            if (i >= 2 && watch.ElapsedTicks < best) best = watch.ElapsedTicks;
        }

        GC.KeepAlive(sink);
        return best * 1000.0 / Stopwatch.Frequency;
    }

    /// <summary>300 ms 忙等，把核心频率拉到稳态，避免小块测量落在低频区。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Warmup()
    {
        var accumulator = 0u;
        var deadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency * 3 / 10;
        while (Stopwatch.GetTimestamp() < deadline)
        {
            for (var i = 0; i < 1000; i++) accumulator = accumulator * 1664525u + 1013904223u;
        }

        GC.KeepAlive(accumulator);
    }

    private static List<(int Offset, int Length)> FindIdatChunks(byte[] stream)
    {
        var chunks = new List<(int, int)>();
        var position = 8;
        while (position + 12 <= stream.Length)
        {
            var declared = ((uint)stream[position] << 24) | ((uint)stream[position + 1] << 16) | ((uint)stream[position + 2] << 8) | stream[position + 3];
            var type = ((uint)stream[position + 4] << 24) | ((uint)stream[position + 5] << 16) | ((uint)stream[position + 6] << 8) | stream[position + 7];
            if (type == 0x49444154) chunks.Add((position, (int)declared));
            if (type == 0x49454E44) break;
            position += 12 + (int)declared;
        }

        return chunks;
    }

    private static uint[][] BuildTables()
    {
        var tables = new uint[16][];
        tables[0] = new uint[256];
        for (var n = 0; n < 256; n++)
        {
            var c = (uint)n;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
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

    private static uint[] BuildFlat()
    {
        var tables = BuildTables();
        var flat = new uint[16 * 256];
        for (var i = 0; i < 16; i++) Array.Copy(tables[i], 0, flat, i * 256, 256);
        return flat;
    }
}
