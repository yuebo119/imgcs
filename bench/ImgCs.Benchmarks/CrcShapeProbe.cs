// CRC32 形态定位探针（2026-11-22）。
//
// 事实：真实 PNG 解码流程（`--kernel png-dec <白噪流>`）里 8.3 MB IDAT 的 CRC 是 10.39 ms，
// 而独立沙盒对同样 8.3 MB 冷态缓冲只要 2.90 ms。二者算法相同，差 3.6×，
// 且本机 L2 = 16 MB（8.3 MB 装得下），所以「冷内存」不是解释。
//
// 本探针对**真实流的同一段 payload** 跑四种形态，同进程交替，定位差异来源：
//   P  生产实现 ImgCs.Core.Crc32.Compute（跨程序集，静态字段 Tables 每轮间接寻址）
//   L  同代码但把 Tables 缓存到局部变量（bench 内实现）
//   R  生产代码逐字复制到 bench（同程序集、静态字段、无局部缓存）
//   W  逐字节版（量的下限参照）
//
// 用法：--kernel crc-shape <流路径>
using System.Buffers.Binary;
using System.Diagnostics;

namespace ImgCs.Benchmarks;

internal static class CrcShapeProbe
{
    private static uint[][] _tables = null!;

    public static int Run(string? streamPath)
    {
        _tables = BuildTables();
        if (streamPath is null || !File.Exists(streamPath))
        {
            Console.WriteLine("用法：--kernel crc-shape <PNG 流路径>");
            return 1;
        }

        var stream = File.ReadAllBytes(streamPath);
        if (!TryFindIdat(stream, out var offset, out var length))
        {
            Console.WriteLine("未找到 IDAT");
            return 1;
        }

        var payload = stream.AsSpan(offset + 4, length); // 与 PngParser 的 Slice(position+4, 4+length) 对齐（含类型字段）
        Console.WriteLine($"流 {Path.GetFileName(streamPath)} | 总 {stream.Length} B | CRC 段 {payload.Length} B | chunks={CountIdat(stream)}");

        // 正确性：四形态一致
        var p = ImgCs.Core.Crc32.Compute(payload);
        var l = LocalCached(payload);
        var r = LocalStaticField(payload);
        var w = LocalBytewise(payload);
        Console.WriteLine($"正确性 | 生产=0x{p:X8} 局部缓存=0x{l:X8} 逐字复制=0x{r:X8} 逐字节=0x{w:X8} | 全一致={p == l && l == r && r == w}");

        // 同进程交替测量（每形态 15 轮取最小值；同一段数据，热态一致）
        var mp = Measure(payload, 0);
        var ml = Measure(payload, 1);
        var mr = Measure(payload, 2);
        var mw = Measure(payload, 3);

        static string Row(string name, double ms, int bytes) => $"{name,-22} {ms,7:F3} ms | {bytes / (ms * 1e6),6:F2} GB/s";
        Console.WriteLine();
        Console.WriteLine(Row("P 生产（跨程序集）", mp, payload.Length));
        Console.WriteLine(Row("L 局部缓存 tables", ml, payload.Length));
        Console.WriteLine(Row("R 生产代码逐字复制", mr, payload.Length));
        Console.WriteLine(Row("W 逐字节", mw, payload.Length));
        Console.WriteLine();
        Console.WriteLine($"对生产：局部缓存 {mp / ml:F2}x、逐字复制 {mp / mr:F2}x");
        return 0;
    }

    private static double Measure(ReadOnlySpan<byte> data, int kind)
    {
        var sink = 0u;
        var best = long.MaxValue;
        for (var i = 0; i < 17; i++)
        {
            var watch = Stopwatch.StartNew();
            sink ^= kind switch
            {
                0 => ImgCs.Core.Crc32.Compute(data),
                1 => LocalCached(data),
                2 => LocalStaticField(data),
                _ => LocalBytewise(data),
            };
            watch.Stop();
            if (i >= 2 && watch.ElapsedTicks < best) best = watch.ElapsedTicks;
        }

        GC.KeepAlive(sink);
        return best * 1000.0 / Stopwatch.Frequency;
    }

    // ---- P 的等价实现但 Tables 缓存在局部变量 ----
    private static uint LocalCached(ReadOnlySpan<byte> data)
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

    // ---- R 生产代码逐字复制：每轮 Tables 静态字段间接寻址，无局部缓存 ----
    private static uint LocalStaticField(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        var length = data.Length;
        var index = 0;
        for (; index + 16 <= length; index += 16)
        {
            var w0 = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(index, 4)) ^ crc;
            var w1 = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(index + 4, 4));
            var w2 = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(index + 8, 4));
            var w3 = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(index + 12, 4));
            crc = _tables[15][w0 & 0xFF] ^ _tables[14][(w0 >> 8) & 0xFF] ^ _tables[13][(w0 >> 16) & 0xFF] ^ _tables[12][w0 >> 24]
                ^ _tables[11][w1 & 0xFF] ^ _tables[10][(w1 >> 8) & 0xFF] ^ _tables[9][(w1 >> 16) & 0xFF] ^ _tables[8][w1 >> 24]
                ^ _tables[7][w2 & 0xFF] ^ _tables[6][(w2 >> 8) & 0xFF] ^ _tables[5][(w2 >> 16) & 0xFF] ^ _tables[4][w2 >> 24]
                ^ _tables[3][w3 & 0xFF] ^ _tables[2][(w3 >> 8) & 0xFF] ^ _tables[1][(w3 >> 16) & 0xFF] ^ _tables[0][w3 >> 24];
        }

        for (; index < length; index++) crc = _tables[0][(byte)(crc ^ data[index])] ^ (crc >> 8);
        return ~crc;
    }

    private static uint LocalBytewise(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var value in data) crc = _tables[0][(byte)(crc ^ value)] ^ (crc >> 8);
        return ~crc;
    }

    private static bool TryFindIdat(byte[] stream, out int offset, out int length)
    {
        offset = 0;
        length = 0;
        var position = 8;
        while (position + 12 <= stream.Length)
        {
            var declared = ((uint)stream[position] << 24) | ((uint)stream[position + 1] << 16) | ((uint)stream[position + 2] << 8) | stream[position + 3];
            var type = ((uint)stream[position + 4] << 24) | ((uint)stream[position + 5] << 16) | ((uint)stream[position + 6] << 8) | stream[position + 7];
            if (type == 0x49444154)
            {
                offset = position + 4; // 从类型字段起，与 PngParser 一致
                length = (int)declared;
                return true;
            }

            position += 12 + (int)declared;
        }

        return false;
    }

    private static int CountIdat(byte[] stream)
    {
        var count = 0;
        var position = 8;
        while (position + 12 <= stream.Length)
        {
            var declared = ((uint)stream[position] << 24) | ((uint)stream[position + 1] << 16) | ((uint)stream[position + 2] << 8) | stream[position + 3];
            var type = ((uint)stream[position + 4] << 24) | ((uint)stream[position + 5] << 16) | ((uint)stream[position + 6] << 8) | stream[position + 7];
            if (type == 0x49444154) count++;
            if (type == 0x49454E44) break;
            position += 12 + (int)declared;
        }

        return count;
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
}
