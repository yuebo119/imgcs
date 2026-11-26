namespace ImgCs.Benchmarks;

/// <summary>
/// JPEG 熵解码的「表内预解多符号」沙盒（BL-40 未覆盖的形态）。
///
/// 与既有尝试的区别：
/// - BL-40 的 TryDecodeTwo 是「peek 到 len1+9 位 → 查两次表 → 一起提交」，本质仍是两次查表。
/// - BL-41 是「加宽位宽」，表项仍是单符号。
/// - 本沙盒建一张 2^12 项的表，每项直接存「一次查表能解出的 1–2 个符号 + 总位数」，
///   查表次数与符号数解耦。
///
/// 本探针不依赖库内部类型：自己实现最小位读取（MSB 优先、跳过 0xFF00 填充），
/// 单符号与多符号两条路径共用同一份位流与同一份码表，直接比较每符号成本。
/// </summary>
internal static class JpegMultiSymbolProbe
{
    private const int FastBits = 9;
    private const int WideBits = 16;

    public static int Run(string streamPath)
    {
        var stream = File.ReadAllBytes(streamPath);
        Console.WriteLine($"流：{Path.GetFileName(streamPath)}（{stream.Length} 字节）");

        if (!TryLoadScan(stream, out var dcCounts, out var dcValues, out var acCounts, out var acValues, out var entropy))
        {
            Console.Error.WriteLine("解析失败（只支持基线单扫描）");
            return 1;
        }

        var acCodes = BuildCanonicalCodes(acCounts, acValues);
        if (acCodes.Count == 0)
        {
            Console.Error.WriteLine("AC 表为空");
            return 1;
        }

        // 表宽扫描：单符号 vs 多符号，每个宽度都用「同宽单符号」作公平对照。
        // 生产用 9 位单符号，故额外报一档 9 位作为现网基线。
        Console.WriteLine($"AC 码字 {acCodes.Count} 个；熵段 {entropy.Length} 字节");
        Console.WriteLine($"{"表宽",4} {"覆盖",6} {"单符号 ns",10} {"多符号 ns",10} {"双符号",8} {"比值",7} {"表大小",8}");

        long referenceHash = 0;
        foreach (var bits in new[] { 9, 12, 14, 16 })
        {
            var covered = acCodes.Count(c => c.Length <= bits);
            var single = BuildFastTable(acCodes, bits);
            var wide = BuildMultiSymbolTable(acCodes, bits);
            var s = Measure(single, wide, entropy, useWide: false, bits, acCodes);
            var m = Measure(single, wide, entropy, useWide: true, bits, acCodes);
            if (referenceHash == 0) referenceHash = s.Hash;
            var ok = s.Hash == m.Hash ? "" : " 序列不一致";
            Console.WriteLine($"{bits,4} {100.0 * covered / acCodes.Count,5:F1}% {s.NsPerSymbol,10:F3} {m.NsPerSymbol,10:F3} {m.DoubleRate,7:P1} {s.NsPerSymbol / m.NsPerSymbol,7:F3}x {wide.Length * 8 / 1024,6} KB{ok}");
        }

        return 0;
    }

    private static List<(int Length, int Code, int Symbol)> BuildCanonicalCodes(byte[] counts, byte[] values)
    {
        var list = new List<(int, int, int)>();
        var code = 0;
        var index = 0;
        for (var length = 1; length <= 16; length++)
        {
            for (var i = 0; i < counts[length - 1]; i++)
            {
                if (index < values.Length) list.Add((length, code, values[index]));
                code++;
                index++;
            }

            code <<= 1;
        }

        return list;
    }

    private static ushort[] BuildFastTable(List<(int Length, int Code, int Symbol)> codes, int bits)
    {
        var table = new ushort[1 << bits];
        foreach (var (len, code, symbol) in codes)
        {
            if (len > bits) continue;
            // 码字右对齐，索引取高位：baseIndex = code << (bits - len)
            var shift = bits - len;
            var baseIndex = code << shift;
            for (var m = 0; m < (1 << shift); m++)
            {
                table[baseIndex + m] = (ushort)((symbol << 8) | len);
            }
        }

        return table;
    }

    /// <summary>表项：低 8 位总位数、次 8 位符号1、再次 8 位符号2、bit24 有无符号2、bit25 需走慢路径。</summary>
    private static ulong[] BuildMultiSymbolTable(List<(int Length, int Code, int Symbol)> codes, int bits)
    {
        var size = 1 << bits;
        var entries = new ulong[size];
        var ordered = codes.OrderBy(c => c.Length).ToArray();
        var shortCodes = ordered.Where(c => c.Length <= bits).ToArray();

        for (var index = 0; index < size; index++)
        {
            var sym1 = -1;
            var len1 = 0;
            foreach (var (len, code, symbol) in shortCodes)
            {
                if ((index >> (bits - len)) == code) { sym1 = symbol; len1 = len; break; }
            }

            if (sym1 < 0)
            {
                // 首符号超过快表宽度：标记为慢路径（沙盒里用逐位兜底）
                entries[index] = 1UL << 25;
                continue;
            }

            var remaining = bits - len1;
            var packed = (ulong)(uint)len1 | ((ulong)(uint)sym1 << 8);
            if (remaining > 0)
            {
                // 第二符号：index 的低 remaining 位紧跟第一码字之后，其高 len 位须等于 code
                var probe = index & ((1 << remaining) - 1);
                foreach (var (len, code, symbol) in shortCodes)
                {
                    // 第二符号必须完整落在表宽内（len1 + len <= bits），否则该条目不可用
                    if (len > remaining) continue;
                    if ((probe >> (remaining - len)) == code)
                    {
                        packed = (ulong)(uint)(len1 + len) | ((ulong)(uint)sym1 << 8)
                            | ((ulong)(uint)symbol << 16) | (1UL << 24);
                        break;
                    }
                }
            }

            entries[index] = packed;
        }

        return entries;
    }

    /// <summary>统计快表未命中比例：用慢路径（逐位比较）完整解一遍，与快表命中率对照。</summary>
    private static (long Misses, long Total) CountFastMisses(ushort[] fast, byte[] entropy)
    {
        var reader = new MiniBitReader(entropy);
        var misses = 0L;
        var total = 0L;
        while (reader.TryPeek(FastBits, out var look))
        {
            var e = fast[look];
            total++;
            if (e == 0 || (e & 0xFF) == 0)
            {
                misses++;
                break; // 沙盒不实现慢路径，遇未命中即停
            }

            reader.Consume(e & 0xFF);
        }

        return (misses, total);
    }

    private static List<int> TraceSymbols(ushort[] fast, ulong[]? wide, byte[] entropy, bool useWide, int bits,
        List<(int Length, int Code, int Symbol)> codes, int limit)
    {
        var result = new List<int>();
        var reader = new MiniBitReader(entropy);
        var slow = new SlowDecoder(codes);
        while (result.Count < limit && reader.TryPeek(bits, out var look))
        {
            if (useWide)
            {
                var e = wide![look];
                if ((e & (1UL << 25)) != 0) { if (!slow.TryDecodeFrom(ref reader, out var s)) break; result.Add(s); continue; }
                result.Add((int)((e >> 8) & 0xFF));
                if ((e & (1UL << 24)) != 0) result.Add((int)((e >> 16) & 0xFF));
                reader.Consume((int)(e & 0xFF));
            }
            else
            {
                var e = fast[look];
                if (e == 0 || (e & 0xFF) == 0) { if (!slow.TryDecodeFrom(ref reader, out var s)) break; result.Add(s); continue; }
                result.Add(e >> 8);
                reader.Consume(e & 0xFF);
            }
        }

        return result;
    }

    private static (long Symbols, double Ms, double NsPerSymbol, long Hash, double DoubleRate) Measure(
        ushort[] fast, ulong[] wide, byte[] entropy, bool useWide, int bits,
        List<(int Length, int Code, int Symbol)> codes)
    {
        const int Rounds = 20;
        var symbols = 0L;
        var hash = 17L;
        var doubles = 0L;

        for (var i = 0; i < 3; i++) Replay(fast, wide, entropy, useWide, bits, codes, ref symbols, ref hash, ref doubles);
        symbols = 0;
        hash = 17L;
        doubles = 0;

        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        for (var r = 0; r < Rounds; r++) Replay(fast, wide, entropy, useWide, bits, codes, ref symbols, ref hash, ref doubles);
        var ms = (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency / Rounds;
        var perRound = symbols / Rounds;
        return (perRound, ms, ms * 1_000_000 / Math.Max(1, perRound), hash, (double)doubles / Rounds / Math.Max(1, perRound));
    }

    private static void Replay(
        ushort[] fast, ulong[] wide, byte[] entropy, bool useWide, int bits,
        List<(int Length, int Code, int Symbol)> acCodes,
        ref long symbols, ref long hash, ref long doubles)
    {
        var reader = new MiniBitReader(entropy);
        var slow = new SlowDecoder(acCodes);

        while (reader.TryPeek(bits, out var look))
        {
            if (useWide)
            {
                var entry = wide[look];
                if ((entry & (1UL << 25)) != 0)
                {
                    // 首符号超快表宽度：交慢路径（沙盒里用独立逐位解码器，成本计入）
                    if (!slow.TryDecodeFrom(ref reader, out var s)) break;
                    symbols++;
                    hash = hash * 31 + s;
                    continue;
                }

                var len = (int)(entry & 0xFF);
                var s1 = (int)((entry >> 8) & 0xFF);
                symbols++;
                hash = hash * 31 + s1;
                if ((entry & (1UL << 24)) != 0)
                {
                    var s2 = (int)((entry >> 16) & 0xFF);
                    symbols++;
                    doubles++;
                    hash = hash * 31 + s2;
                }

                reader.Consume(len);
            }
            else
            {
                var entry = fast[look];
                if (entry == 0 || (entry & 0xFF) == 0)
                {
                    if (!slow.TryDecodeFrom(ref reader, out var s)) break;
                    symbols++;
                    hash = hash * 31 + s;
                    continue;
                }

                symbols++;
                hash = hash * 31 + (entry >> 8);
                reader.Consume(entry & 0xFF);
            }
        }
    }

    /// <summary>逐位慢路径：按码表逐位比较（最长 16 位），用于首符号超快表宽度时兜底。</summary>
    private sealed class SlowDecoder
    {
        private readonly List<(int Length, int Code, int Symbol)> _codes;

        public SlowDecoder(List<(int Length, int Code, int Symbol)> codes) => _codes = codes;

        public bool TryDecodeFrom(ref MiniBitReader reader, out int symbol)
        {
            symbol = 0;
            for (var length = 1; length <= 16; length++)
            {
                if (!reader.TryPeek(length, out var bits)) return false;
                foreach (var (len, c, s) in _codes)
                {
                    if (len == length && c == bits)
                    {
                        symbol = s;
                        reader.Consume(length);
                        return true;
                    }
                }
            }

            return false;
        }
    }

    /// <summary>最小位读取器：MSB 优先，跳过 0xFF00 填充，遇标记停止。</summary>
    private sealed class MiniBitReader
    {
        private readonly byte[] _data;
        private int _offset;
        private ulong _buffer;
        private int _bitCount;

        public MiniBitReader(byte[] data) => _data = data;

        public bool TryPeek(int count, out int value)
        {
            value = 0;
            while (_bitCount < count)
            {
                if (_offset >= _data.Length) return false;
                var b = _data[_offset];
                if (b == 0xFF)
                {
                    if (_offset + 1 >= _data.Length) return false;
                    if (_data[_offset + 1] != 0x00) return false;
                    _offset += 2;
                }
                else
                {
                    _offset++;
                }

                _buffer |= (ulong)b << (56 - _bitCount);
                _bitCount += 8;
            }

            value = (int)(_buffer >> (64 - count));
            return true;
        }

        /// <summary>消费 count 位；同时把已消费字节补回来，避免缓冲耗尽。</summary>
        public void Consume(int count)
        {
            _buffer <<= count;
            _bitCount -= count;
        }

        public int BitCount => _bitCount;
    }

    private static bool TryLoadScan(
        byte[] data, out byte[] dcCounts, out byte[] dcValues,
        out byte[] acCounts, out byte[] acValues, out byte[] entropy)
    {
        dcCounts = new byte[16];
        dcValues = [];
        acCounts = new byte[16];
        acValues = [];
        entropy = [];

        var position = 2;
        while (position + 4 <= data.Length)
        {
            if (data[position] != 0xFF) return false;
            var marker = data[position + 1];
            var length = (data[position + 2] << 8) | data[position + 3];
            if (marker == 0xC4)
            {
                var p = position + 4;
                var end = position + 2 + length;
                while (p < end)
                {
                    var classId = data[p++];
                    var counts = data.AsSpan(p, 16);
                    p += 16;
                    var total = 0;
                    for (var i = 0; i < 16; i++) total += counts[i];
                    var values = data.AsSpan(p, total);
                    p += total;
                    if ((classId >> 4) == 0 && dcValues.Length == 0)
                    {
                        counts.CopyTo(dcCounts);
                        dcValues = values.ToArray();
                    }
                    else if ((classId >> 4) == 1 && acValues.Length == 0)
                    {
                        counts.CopyTo(acCounts);
                        acValues = values.ToArray();
                    }
                }
            }
            else if (marker == 0xDA)
            {
                // 熵段：从 SOS 段之后一直到下一个真标记（0xFF 后跟非 0x00 且非 0xFF 的重复）
                var start = position + 2 + length;
                var end = data.Length;
                for (var i = start; i + 1 < data.Length; i++)
                {
                    if (data[i] != 0xFF) continue;
                    var next = data[i + 1];
                    if (next == 0x00 || next == 0xFF) continue;
                    end = i;
                    break;
                }

                entropy = data[start..end];
                return acValues.Length > 0;
            }

            position += 2 + length;
        }

        return false;
    }
}
