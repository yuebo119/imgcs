// PNG 段解析（ISO/IEC 15948）：签名、块表、CRC 校验、IHDR/PLTE/tRNS/IDAT/IEND。
using ImgCs.Core;

namespace ImgCs.Codecs.Png;

internal readonly ref struct PngPlan
{
    public readonly int Width;
    public readonly int Height;
    public readonly int BitDepth;
    public readonly int ColorType;
    public readonly int Interlace;
    public readonly ReadOnlySpan<byte> Palette;
    public readonly ReadOnlySpan<byte> Transparency;
    public readonly bool HasTransparency;
    public readonly int IdatStart;
    public readonly int IdatEnd;

    public PngPlan(int width, int height, int bitDepth, int colorType, int interlace, ReadOnlySpan<byte> palette, ReadOnlySpan<byte> transparency, bool hasTransparency, int idatStart, int idatEnd)
    {
        Width = width;
        Height = height;
        BitDepth = bitDepth;
        ColorType = colorType;
        Interlace = interlace;
        Palette = palette;
        Transparency = transparency;
        HasTransparency = hasTransparency;
        IdatStart = idatStart;
        IdatEnd = idatEnd;
    }
}

internal static class PngParser
{
    /// <summary>诊断：最近一次解析里 CRC 段的累计耗时与校验字节数。按线程隔离。</summary>
    [ThreadStatic] internal static double LastCrcMs;

    [ThreadStatic] internal static long LastCrcBytes;

    public static bool TryParse(ReadOnlySpan<byte> data, out PngPlan plan, out DecodeError error, bool stopAtIdat = false)
    {
        LastCrcMs = 0;
        LastCrcBytes = 0;
        plan = default;
        error = DecodeError.None;
        var width = 0;
        var height = 0;
        var bitDepth = 0;
        var colorType = 0;
        var interlace = 0;
        var palette = ReadOnlySpan<byte>.Empty;
        var transparency = ReadOnlySpan<byte>.Empty;
        var hasTransparency = false;
        var idatStart = 0;
        var idatEnd = 0;
        var idatCount = 0;

        // T-F14：签名常量改静态 span（原每帧一次 8 B 数组分配）。
        ReadOnlySpan<byte> signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        if (data.Length < 8 || !data.Slice(0, 8).SequenceEqual(signature))
        {
            error = DecodeError.InvalidSignature;
            return false;
        }

        var position = 8;
        var sawHeader = false;
        var sawEnd = false;
        var plteSeen = false;

        while (position + 8 <= data.Length)
        {
            var declaredLength = ReadUInt32(data, position);
            if (declaredLength > int.MaxValue)
            {
                error = DecodeError.InvalidData;
                return false;
            }

            var length = (int)declaredLength;
            var type = ChunkId(data.Slice(position + 4, 4));
            if (stopAtIdat && type == Idat)
            {
                // T-O02（InfoOnly）：头部已解析完毕（IHDR/PLTE/tRNS 均在首个 IDAT 前），
                // IDAT 及后续 chunk 不解码也不校验 CRC，InfoOnly 成本从 O(文件) 降到 O(头部)。
                // ADR-037：流式 Identify 可在 IDAT 头后立即停止，不要求 IDAT 载荷与 CRC 已在缓冲内。
                break;
            }

            if (position + 12 + (long)length > data.Length)
            {
                error = DecodeError.Truncated;
                return false;
            }

            var payload = data.Slice(position + 8, length);
            if (type != Idat)
            {
                // T-O02：IDAT 的 CRC 延到解码期与 inflate 连续计算（数据在缓存中），解析期跳过；
                // 其余 chunk 仍在解析期校验。InfoOnly 在首个 IDAT 前已 break，不受影响。
                var crc = ReadUInt32(data, position + 8 + length);
                var crcWatch = Diagnostics.Timing ? System.Diagnostics.Stopwatch.StartNew() : null;
                var expected = Crc32.Compute(data.Slice(position + 4, 4 + length));
                crcWatch?.Stop();
                if (Diagnostics.Timing)
                {
                    LastCrcMs += crcWatch!.Elapsed.TotalMilliseconds;
                    LastCrcBytes += length + 4;
                }

                if (crc != expected)
                {
                    error = DecodeError.InvalidData; // CRC 不符
                    return false;
                }
            }

            switch (type)
            {
                case Ihdr when length == 13:
                    if (sawHeader) { error = DecodeError.InvalidData; return false; }
                    sawHeader = true;
                    width = (int)ReadUInt32(data, position + 8);
                    height = (int)ReadUInt32(data, position + 12);
                    bitDepth = data[position + 16];
                    colorType = data[position + 17];
                    var compression = data[position + 18];
                    var filterMethod = data[position + 19];
                    interlace = data[position + 20];

                    if (width <= 0 || height <= 0) { error = DecodeError.InvalidData; return false; }
                    if (!ImageSizeLimits.IsValidAboveDefault(width, height)) { error = DecodeError.DimensionTooLarge; return false; }
                    if (compression != 0 || filterMethod != 0) { error = DecodeError.UnsupportedFeature; return false; }
                    if (interlace is not (0 or 1)) { error = DecodeError.InvalidData; return false; }
                    if (!IsValidColorType(colorType, bitDepth)) { error = DecodeError.UnsupportedFeature; return false; }
                    break;

                case Plte:
                    // 审计修复（2026-12-14）：PLTE 只允许在 IHDR 之后、首个 IDAT 之前出现一次；
                    // 顺序或重复违规曾静默接受。tRNS 长度按颜色类型校验（调色板 ≤ 条目数，
                    // 灰度 ≤ 2 字节，真彩 6 字节，带 alpha 类型不得出现）。
                    if (!sawHeader || idatCount > 0 || plteSeen) { error = DecodeError.InvalidData; return false; }
                    if (length < 3 || length > 768 || length % 3 != 0) { error = DecodeError.InvalidData; return false; }
                    plteSeen = true;
                    palette = payload;
                    break;

                case Trns:
                    if (!sawHeader || idatCount > 0 || hasTransparency) { error = DecodeError.InvalidData; return false; }
                    if (!IsValidTransparencyLength(colorType, length, palette.Length)) { error = DecodeError.InvalidData; return false; }
                    transparency = payload;
                    hasTransparency = true;
                    break;

                case Idat:
                    // 审计修复（2026-12-14）：零长 IDAT 曾被判 InvalidData，宽松解码器可跳过。
                    if (length > 0)
                    {
                        if (idatCount == 0) idatStart = position + 8;
                        idatEnd = position + 8 + length;
                        idatCount++;
                    }

                    break;

                case Iend:
                    if (length != 0) { error = DecodeError.InvalidData; return false; }
                    position += 12;
                    sawEnd = true;
                    goto done;

                case Ihdr:
                    error = DecodeError.InvalidData;
                    return false;
            }

            position += 12 + length;
        }

        done:
        if (!sawHeader)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        if (!stopAtIdat && idatCount == 0)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        // 缺 IEND（数据在块边界处提前结束）按截断处理；InfoOnly 在首个 IDAT 前 break，不要求 IEND。
        if (!stopAtIdat && !sawEnd)
        {
            error = DecodeError.Truncated;
            return false;
        }

        if (colorType == 3 && palette.IsEmpty)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        plan = new PngPlan(width, height, bitDepth, colorType, interlace, palette, transparency, hasTransparency, idatStart, idatEnd);
        return true;
    }

    private static uint ReadUInt32(ReadOnlySpan<byte> data, int offset) =>
        ((uint)data[offset] << 24) | ((uint)data[offset + 1] << 16) | ((uint)data[offset + 2] << 8) | data[offset + 3];

    /// <summary>tRNS 长度合法性（PNG 规范 11.3.2）：调色板为 1 到条目数，灰度 2 字节，
    /// 真彩 6 字节，带 alpha 的颜色类型不得出现 tRNS。</summary>
    private static bool IsValidTransparencyLength(int colorType, int length, int paletteBytes) => colorType switch
    {
        3 => length >= 1 && length <= paletteBytes / 3,
        0 => length == 2,
        2 => length == 6,
        _ => false,
    };

    private const uint Ihdr = 0x49484452;
    private const uint Plte = 0x504C5445;
    private const uint Trns = 0x74524E53;
    private const uint Idat = 0x49444154;
    private const uint Iend = 0x49454E44;

    private static uint ChunkId(ReadOnlySpan<byte> type) =>
        (uint)(type[0] << 24 | type[1] << 16 | type[2] << 8 | type[3]);

    private static bool IsValidColorType(int colorType, int bitDepth) => colorType switch
    {
        0 => bitDepth is 1 or 2 or 4 or 8 or 16,   // 灰度
        2 => bitDepth is 8 or 16,                 // RGB
        3 => bitDepth is 1 or 2 or 4 or 8,        // 调色板
        4 => bitDepth is 8 or 16,                 // 灰度 + Alpha
        6 => bitDepth is 8 or 16,                 // RGBA
        _ => false,
    };
}
