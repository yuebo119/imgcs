// VP8L 熵段：前缀码表读取与主循环（literal / LZ77 复制 / 颜色缓存），含三条专用拷贝路径。
using System.Runtime.InteropServices;
using ImgCs.Core.Simd;

namespace ImgCs.Codecs.Webp;

internal static partial class Vp8lDecoder
{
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
            // 位流耗尽而像素未满 = 截断流。Huffman/前缀读取在 EOF 返回 0，
            // 不检查会把剩余像素按 0 符号填充并返回成功（P0-B03）。
            if (reader.AtEnd) { Error = Vp8lDecodeError.InvalidData; return false; }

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
                        ref var dst = ref MemoryMarshal.GetReference(pixels);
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
                    ref var pixBase = ref MemoryMarshal.GetReference(pixels);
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
