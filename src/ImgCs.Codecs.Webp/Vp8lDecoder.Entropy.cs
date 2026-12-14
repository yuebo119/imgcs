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

        Vp8lHuffman[] singleGroup = [];
        Vp8lHuffman[][]? groups = null;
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

                // 组数安全上限（P0-F02）：meta 熵图每像素的 code 字段是 16 位，上限 65535，
                // 逐组读表会放大成 65536 组 × 5 表的分配（每表含 256 项码长数组与快表）。
                // 现有语料实测组数 ≤ 2（maxCode ≤ 1），4096 留有四个数量级余量。
                // 位流前置校验：每张 simple 码表至少 4 位（simple 标志 1 + 符号数 1 + 位宽 1 + 符号 1），
                // 五张表至少 20 位，剩余位数不足即必失败，先于任何组分配返回。
                if (maxCode >= MaxMetaGroups) { Error = Vp8lDecodeError.InvalidData; return false; }
                if ((long)(maxCode + 1) * 20 > reader.RemainingBits) { Error = Vp8lDecodeError.InvalidData; return false; }

                if (metaProf) { MetaMaxCode = maxCode; MetaSubMs += EntropyTick(outerStamp); outerStamp = System.Diagnostics.Stopwatch.GetTimestamp(); }
                groups = new Vp8lHuffman[maxCode + 1][];
                if (metaProf) _usedGroups = new bool[maxCode + 1];
                for (var i = 0; i < groups.Length; i++)
                {
                    var group = ReadGroup(ref reader, cache.Length);
                    if (group is null) { Error = Vp8lDecodeError.InvalidData; return false; }
                    groups[i] = group;
                    if (metaProf) MetaGroupsRead++;
                }
            }
            else
            {
                var group = ReadGroup(ref reader, cache.Length);
                if (group is null) { Error = Vp8lDecodeError.InvalidData; return false; }
                singleGroup = group;
                if (metaProf) MetaGroupsRead++;
            }
        }
        else
        {
            var group = ReadGroup(ref reader, cache.Length);
            if (group is null) { Error = Vp8lDecodeError.InvalidData; return false; }
            singleGroup = group;
            if (metaProf) MetaGroupsRead++;
        }
        if (metaProf) { MetaGroupMs += EntropyTick(outerStamp); }

        var prof = ProfileEntropySplit;
        var stamp = prof ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
        if (PhaseTrace) LastCacheSize = cache.Length;
        var position = 0;
        var total = width * height;

        // 组表五张全部非空（ReadGroup 的失败判据），解构为局部变量：
        // 主循环每像素省 5 次数组索引与 null 检查；组切换时才重新解构。
        // 走 meta 组时 singleGroup 为空数组，初值在循环首轮由 groups[meta] 覆盖。
        Vp8lHuffman greenTable = null!, redTable = null!, blueTable = null!, alphaTable = null!, distanceTable = null!;
        if (groups is null)
        {
            greenTable = singleGroup[0];
            redTable = singleGroup[1];
            blueTable = singleGroup[2];
            alphaTable = singleGroup[3];
            distanceTable = singleGroup[4];
        }

        while (position < total)
        {
            // 位流耗尽而像素未满 = 截断流。Huffman/前缀读取在 EOF 返回 0，
            // 不检查会把剩余像素按 0 符号填充并返回成功（P0-B03）。
            if (reader.AtEnd) { Error = Vp8lDecodeError.InvalidData; return false; }

            if (groups is not null)
            {
                var x = position % width;
                var y = position / width;
                var entropyIndex = (y >> prefixBits) * entropyWidth + (x >> prefixBits);
                var meta = entropyIndex < entropyImage!.Length ? (int)((entropyImage[entropyIndex] >> 8) & 0xFFFF) : 0;
                if (meta >= groups.Length) { Error = Vp8lDecodeError.InvalidData; return false; }
                if (metaProf && _usedGroups is not null) _usedGroups[meta] = true;
                var group = groups[meta];
                greenTable = group[0];
                redTable = group[1];
                blueTable = group[2];
                alphaTable = group[3];
                distanceTable = group[4];
            }

            if (prof) { LastEntropySplit.RestMs += EntropyTick(stamp); stamp = System.Diagnostics.Stopwatch.GetTimestamp(); }

            var green = greenTable.Decode(ref reader);
            // 审计修复（2026-12-14）：Huffman 解码失败返回 -1（超订阅表或流截断），不再静默成符号 0。
            if (green < 0) { Error = Vp8lDecodeError.InvalidData; return false; }
            if (PhaseTrace) SymbolCounts.Green++;
            if (Trace && position < 12) Log.Add($"pos={position} s={green}");

            if (green < 256)
            {
                var red = redTable.Decode(ref reader);
                var blue = blueTable.Decode(ref reader);
                var alpha = alphaTable.Decode(ref reader);
                if (red < 0 || blue < 0 || alpha < 0) { Error = Vp8lDecodeError.InvalidData; return false; }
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
                var distanceCode = distanceTable.Decode(ref reader);
                if (distanceCode < 0) { Error = Vp8lDecodeError.InvalidData; return false; }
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

    /// <summary>meta 码表组数上限（P0-F02）；现有语料实测组数 ≤ 2。</summary>
    private const int MaxMetaGroups = 4096;

    /// <summary>
    /// 读一组前缀码（绿 / 红 / 蓝 / 透明度 / 距离五张表）。
    /// 任一表非法即整组失败（P0-F01）：全零码长表不是合法编码形态（规范要求码树为满二叉树，
    /// 单叶子表以「单个码长 1」表达，空前缀码写为含单符号 0 的表），把缺失通道按符号 0 继续解
    /// 会静默产出错误像素。五张表全部非空是调用方省略 null 检查的前提。
    /// </summary>
    private static Vp8lHuffman[]? ReadGroup(ref Vp8lBitReader reader, int cacheSize)
    {
        var group = new Vp8lHuffman[5];
        var green = ReadPrefixCode(ref reader, 256 + 24 + cacheSize);
        if (green is null) { Error = Vp8lDecodeError.InvalidData; return null; }
        group[0] = green;
        var red = ReadPrefixCode(ref reader, 256);
        if (red is null) { Error = Vp8lDecodeError.InvalidData; return null; }
        group[1] = red;
        var blue = ReadPrefixCode(ref reader, 256);
        if (blue is null) { Error = Vp8lDecodeError.InvalidData; return null; }
        group[2] = blue;
        var alpha = ReadPrefixCode(ref reader, 256);
        if (alpha is null) { Error = Vp8lDecodeError.InvalidData; return null; }
        group[3] = alpha;
        var distance = ReadPrefixCode(ref reader, 40);
        if (distance is null) { Error = Vp8lDecodeError.InvalidData; return null; }
        group[4] = distance;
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
            if (code < 0) { Error = Vp8lDecodeError.InvalidData; return null; }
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
}
