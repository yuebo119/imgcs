// PNG 段解析（ISO/IEC 15948）：签名、块表、CRC 校验、IHDR/PLTE/tRNS/IDAT/IEND。
using ImgCs.Core;

namespace ImgCs.Codecs.Png;

internal sealed class PngFile
{
    public int Width;
    public int Height;
    public int BitDepth;
    public int ColorType;
    public int Interlace;
    public byte[]? Palette;     // 调色板，长度 3 至 768
    public byte[]? Transparency;

    /// <summary>
    /// IDAT 段表。容量 8 预分配（覆盖实际文件的段数；超出时 List 自行扩容），
    /// 相比默认空 List 少两次数组增长（ADR-003 检查方式第 1 条 &lt; 1 KB/次）。
    /// </summary>
    public List<(int Offset, int Length)> IdatSpans = new(8);
    public int IdatStart;
    public int IdatEnd;
    public int IendOffset;
}

internal static class PngParser
{
    /// <summary>诊断：最近一次解析里 CRC 段的累计耗时与校验字节数。</summary>
    internal static double LastCrcMs;

    internal static long LastCrcBytes;

    public static bool TryParse(ReadOnlySpan<byte> data, out PngFile file, out DecodeError error)
    {
        LastCrcMs = 0;
        LastCrcBytes = 0;
        file = new PngFile();
        error = DecodeError.None;

        var signature = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        if (data.Length < 8 || !data.Slice(0, 8).SequenceEqual(signature))
        {
            error = DecodeError.InvalidSignature;
            return false;
        }

        var position = 8;
        var sawHeader = false;

        while (position + 12 <= data.Length)
        {
            var declaredLength = ReadUInt32(data, position);
            if (declaredLength > int.MaxValue)
            {
                error = DecodeError.InvalidData;
                return false;
            }

            var length = (int)declaredLength;
            if (position + 12 + (long)length > data.Length)
            {
                error = DecodeError.Truncated;
                return false;
            }

            var type = ChunkId(data.Slice(position + 4, 4));
            var payload = data.Slice(position + 8, length);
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

            switch (type)
            {
                case Ihdr when length == 13:
                    if (sawHeader) { error = DecodeError.InvalidData; return false; }
                    sawHeader = true;
                    file.Width = (int)ReadUInt32(data, position + 8);
                    file.Height = (int)ReadUInt32(data, position + 12);
                    file.BitDepth = data[position + 16];
                    file.ColorType = data[position + 17];
                    var compression = data[position + 18];
                    var filterMethod = data[position + 19];
                    file.Interlace = data[position + 20];

                    if (file.Width <= 0 || file.Height <= 0) { error = DecodeError.InvalidData; return false; }
                    if (!DecodeOptions.Default.IsValid(file.Width, file.Height)) { error = DecodeError.DimensionTooLarge; return false; }
                    if (compression != 0 || filterMethod != 0) { error = DecodeError.UnsupportedFeature; return false; }
                    if (file.Interlace is not (0 or 1)) { error = DecodeError.InvalidData; return false; }
                    if (!IsValidColorType(file.ColorType, file.BitDepth)) { error = DecodeError.UnsupportedFeature; return false; }
                    break;

                case Plte:
                    if (length < 3 || length > 768 || length % 3 != 0) { error = DecodeError.InvalidData; return false; }
                    file.Palette = payload.ToArray();
                    break;

                case Trns:
                    file.Transparency = payload.ToArray();
                    break;

                case Idat:
                    if (length == 0) { error = DecodeError.InvalidData; return false; }
                    file.IdatSpans.Add((position + 8, length));
                    break;

                case Iend:
                    if (length != 0) { error = DecodeError.InvalidData; return false; }
                    file.IendOffset = position;
                    position += 12;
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

        if (file.IdatSpans.Count == 0)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        if (file.ColorType == 3 && file.Palette is null)
        {
            error = DecodeError.InvalidData;
            return false;
        }

        file.IdatStart = file.IdatSpans[0].Offset;
        file.IdatEnd = file.IdatSpans[^1].Offset + file.IdatSpans[^1].Length;
        return true;
    }

    private static uint ReadUInt32(ReadOnlySpan<byte> data, int offset) =>
        ((uint)data[offset] << 24) | ((uint)data[offset + 1] << 16) | ((uint)data[offset + 2] << 8) | data[offset + 3];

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
