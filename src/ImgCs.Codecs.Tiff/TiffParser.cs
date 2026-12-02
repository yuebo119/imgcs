// TIFF IFD 解析（TIFF 6.0）：标签读取、类型处理、多页/BigTIFF/Orientation 拒绝。
using System.Buffers.Binary;

namespace ImgCs.Codecs.Tiff;

internal readonly ref struct TiffValues
{
    private readonly ReadOnlySpan<byte> _data;
    private readonly int _elementSize;
    private readonly bool _littleEndian;

    public TiffValues(ReadOnlySpan<byte> data, int elementSize, bool littleEndian)
    {
        _data = data;
        _elementSize = elementSize;
        _littleEndian = littleEndian;
    }

    public int Length => _elementSize == 0 ? 0 : _data.Length / _elementSize;

    public int this[int index]
    {
        get
        {
            var offset = index * _elementSize;
            return _elementSize switch
            {
                1 => _data[offset],
                2 => _littleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(_data.Slice(offset, 2)) : BinaryPrimitives.ReadUInt16BigEndian(_data.Slice(offset, 2)),
                4 => _littleEndian ? BinaryPrimitives.ReadInt32LittleEndian(_data.Slice(offset, 4)) : BinaryPrimitives.ReadInt32BigEndian(_data.Slice(offset, 4)),
                _ => 0,
            };
        }
    }
}

internal ref struct TiffPlan
{
    public bool LittleEndian;
    public int Width;
    public int Height;
    public int BitsPerSample;
    public int SampleFormat;
    public int SamplesPerPixel;
    public int Compression;
    public int Photometric;
    public int Predictor;
    public int PlanarConfiguration;
    public bool HasAlpha;
    public bool AlphaAssociated;
    public int Orientation;

    public TiffValues StripOffsets;
    public TiffValues StripByteCounts;
    public int RowsPerStrip;

    public int TileWidth;
    public int TileLength;
    public TiffValues TileOffsets;
    public TiffValues TileByteCounts;

    public TiffValues ColorMap;

    /// <summary>SampleFormat=3（IEEEFP）且 32 位时为浮点像素（ADR-016）。</summary>
    public bool IsFloat => SampleFormat == 3 && BitsPerSample == 32;
}

internal static class TiffParser
{
    public static bool TryParse(ReadOnlySpan<byte> data, out TiffPlan plan, out DecodeError error) =>
        TryParsePage(data, pageIndex: 0, requireSinglePage: true, out plan, out error);

    /// <summary>
    /// 解析指定页（ADR-019）。<paramref name="requireSinglePage"/> 为 true 时遇到多页直接拒绝，
    /// 保持既有入口行为不变；多页入口传 false 并沿 next IFD 链走到 <paramref name="pageIndex"/>。
    /// </summary>
    public static bool TryParsePage(
        ReadOnlySpan<byte> data,
        int pageIndex,
        bool requireSinglePage,
        out TiffPlan plan,
        out DecodeError error)
    {
        plan = default;
        error = DecodeError.None;

        if (data.Length < 8) { error = DecodeError.Truncated; return false; }

        var little = data[0] == (byte)'I' && data[1] == (byte)'I';
        var big = data[0] == (byte)'M' && data[1] == (byte)'M';
        if (!little && !big) { error = DecodeError.InvalidSignature; return false; }
        plan.LittleEndian = little;

        var magic = ReadUInt16(data, 2, little);
        if (magic == 43) { error = DecodeError.UnsupportedFeature; return false; } // BigTIFF
        if (magic != 42) { error = DecodeError.InvalidData; return false; }

        var ifdOffset = ReadInt32(data, 4, little);
        if (ifdOffset <= 0 || (long)ifdOffset + 2 > data.Length) { error = DecodeError.Truncated; return false; }

        // 沿 next IFD 链走到目标页。
        for (var page = 0; page < pageIndex; page++)
        {
            if (ifdOffset <= 0 || (long)ifdOffset + 2 > data.Length) { error = DecodeError.Truncated; return false; }
            var countAtPage = ReadUInt16(data, ifdOffset, little);
            if (countAtPage == 0 || (long)ifdOffset + 2 + countAtPage * 12L + 4 > data.Length)
            {
                error = DecodeError.InvalidData;
                return false;
            }

            var next = ReadInt32(data, ifdOffset + 2 + countAtPage * 12, little);
            if (next <= 0 || (long)next + 2 > data.Length)
            {
                // 页索引越界（链已结束）。
                error = DecodeError.InvalidData;
                return false;
            }

            ifdOffset = next;
        }

        var entryCount = ReadUInt16(data, ifdOffset, little);
        if (entryCount == 0 || (long)ifdOffset + 2 + entryCount * 12L + 4 > data.Length) { error = DecodeError.Truncated; return false; }

        var tags = new Dictionary<ushort, (int Offset, int Count, int Type)>();
        for (var i = 0; i < entryCount; i++)
        {
            var offset = ifdOffset + 2 + i * 12;
            var tag = ReadUInt16(data, offset, little);
            var type = ReadUInt16(data, offset + 2, little);
            var count = ReadInt32(data, offset + 4, little);
            if (count < 0) { error = DecodeError.InvalidData; return false; }
            tags[tag] = (offset, count, type);
        }

        // 单页入口遇到多页直接拒绝，保持既有语义；多页入口允许。
        var nextIfd = ReadInt32(data, ifdOffset + 2 + entryCount * 12, little);
        if (requireSinglePage && nextIfd != 0) { error = DecodeError.UnsupportedFeature; return false; }

        if (!TryGetInt(data, tags, 256, little, out var width, out error)) return false;
        if (!TryGetInt(data, tags, 257, little, out var height, out error)) return false;
        if (width <= 0 || height <= 0) { error = DecodeError.InvalidData; return false; }
        if (!DecodeOptions.Default.IsValid(width, height)) { error = DecodeError.DimensionTooLarge; return false; }
        plan.Width = width;
        plan.Height = height;

        var bits = GetValues(data, tags, 258, little);
        var firstBits = bits.Length > 0 ? bits[0] : 1;
        plan.BitsPerSample = firstBits;
        for (var i = 1; i < bits.Length; i++)
        {
            if (bits[i] != firstBits) { error = DecodeError.UnsupportedFeature; return false; }
        }

        if (plan.BitsPerSample is not (8 or 16 or 32)) { error = DecodeError.UnsupportedFeature; return false; }

        var sampleFormats = GetValues(data, tags, 339, little);
        plan.SampleFormat = sampleFormats.Length > 0 ? sampleFormats[0] : 1;
        for (var i = 1; i < sampleFormats.Length; i++)
        {
            if (sampleFormats[i] != plan.SampleFormat) { error = DecodeError.UnsupportedFeature; return false; }
        }
        if (plan.SampleFormat == 3)
        {
            // 浮点只支持 32 位 float；double 与其它位深拒绝。
            if (plan.BitsPerSample != 32) { error = DecodeError.UnsupportedFeature; return false; }
        }
        else if (plan.SampleFormat != 1 || plan.BitsPerSample == 32)
        {
            // 有符号整数与 32 位整数暂不支持；32 位仅浮点可用。
            error = DecodeError.UnsupportedFeature;
            return false;
        }

        plan.SamplesPerPixel = TryGetInt(data, tags, 277, little, out var samples, out _) ? samples : 1;
        plan.Compression = TryGetInt(data, tags, 259, little, out var compression, out _) ? compression : 1;
        plan.Photometric = TryGetInt(data, tags, 262, little, out var photometric, out _) ? photometric : 2;
        plan.Predictor = TryGetInt(data, tags, 317, little, out var predictor, out _) ? predictor : 1;
        plan.PlanarConfiguration = TryGetInt(data, tags, 284, little, out var planar, out _) ? planar : 1;
        plan.Orientation = TryGetInt(data, tags, 274, little, out var orientation, out _) ? orientation : 1;

        if (plan.Orientation != 1) { error = DecodeError.UnsupportedFeature; return false; }
        if (plan.PlanarConfiguration != 1) { error = DecodeError.UnsupportedFeature; return false; }
        if (plan.Predictor is not (1 or 2)) { error = DecodeError.UnsupportedFeature; return false; }
        if (plan.Compression is not (1 or 5 or 8 or 32946 or 32773)) { error = DecodeError.UnsupportedFeature; return false; }
        if (plan.Photometric is not (0 or 1 or 2 or 3)) { error = DecodeError.UnsupportedFeature; return false; }
        if (plan.Photometric == 3 && plan.SamplesPerPixel != 1) { error = DecodeError.InvalidData; return false; }

        if (plan.IsFloat)
        {
            // 浮点差分预测与调色板语义未实现，显式拒绝而不是按整数路径误读。
            if (plan.Predictor == 2) { error = DecodeError.UnsupportedFeature; return false; }
            if (plan.Photometric is not (1 or 2)) { error = DecodeError.UnsupportedFeature; return false; }
        }

        if (plan.SamplesPerPixel is < 1 or > 4) { error = DecodeError.UnsupportedFeature; return false; }
        if (plan.Photometric == 2 && plan.SamplesPerPixel < 3) { error = DecodeError.InvalidData; return false; }

        var extraSamples = GetValues(data, tags, 338, little);
        if (extraSamples.Length > 0)
        {
            plan.HasAlpha = true;
            plan.AlphaAssociated = extraSamples[0] == 1;
        }

        if (plan.Photometric == 3)
        {
            var colorMap = GetValues(data, tags, 320, little);
            if (colorMap.Length < 3) { error = DecodeError.InvalidData; return false; }
            plan.ColorMap = colorMap;
        }

        if (tags.TryGetValue(322, out var tileWidthEntry))
        {
            if (!tags.TryGetValue(323, out var tileLengthEntry))
            {
                error = DecodeError.InvalidData;
                return false;
            }

            plan.TileWidth = GetIntValue(data, tileWidthEntry, little);
            plan.TileLength = GetIntValue(data, tileLengthEntry, little);
            plan.TileOffsets = GetValues(data, tags, 324, little);
            plan.TileByteCounts = GetValues(data, tags, 325, little);
            if (plan.TileWidth <= 0 || plan.TileLength <= 0 || plan.TileOffsets.Length == 0 || plan.TileOffsets.Length != plan.TileByteCounts.Length)
            {
                error = DecodeError.InvalidData;
                return false;
            }

            if (plan.TileWidth % 16 != 0) { error = DecodeError.InvalidData; return false; }
        }
        else
        {
            plan.StripOffsets = GetValues(data, tags, 273, little);
            plan.StripByteCounts = GetValues(data, tags, 279, little);
            if (plan.StripOffsets.Length == 0 || plan.StripOffsets.Length != plan.StripByteCounts.Length)
            {
                error = DecodeError.InvalidData;
                return false;
            }

            plan.RowsPerStrip = TryGetInt(data, tags, 278, little, out var rows, out _) && rows > 0 ? Math.Min(rows, plan.Height) : plan.Height;
        }

        for (var i = 0; i < plan.StripOffsets.Length; i++)
        {
            var offset = plan.StripOffsets[i];
            if (offset < 0 || offset > data.Length) { error = DecodeError.InvalidData; return false; }
        }

        for (var i = 0; i < plan.TileOffsets.Length; i++)
        {
            var offset = plan.TileOffsets[i];
            if (offset < 0 || offset > data.Length) { error = DecodeError.InvalidData; return false; }
        }

        for (var i = 0; i < plan.StripByteCounts.Length; i++)
        {
            if (plan.StripByteCounts[i] < 0) { error = DecodeError.InvalidData; return false; }
        }

        for (var i = 0; i < plan.TileByteCounts.Length; i++)
        {
            if (plan.TileByteCounts[i] < 0) { error = DecodeError.InvalidData; return false; }
        }

        return true;
    }

    private static bool TryGetInt(ReadOnlySpan<byte> data, Dictionary<ushort, (int Offset, int Count, int Type)> tags, ushort tag, bool little, out int value, out DecodeError error)
    {
        value = 0;
        error = DecodeError.None;
        if (!tags.TryGetValue(tag, out var entry)) return false;
        value = GetIntValue(data, entry, little);
        return true;
    }

    private static int GetIntValue(ReadOnlySpan<byte> data, (int Offset, int Count, int Type) entry, bool little)
    {
        if (entry.Type == 3)
        {
            // SHORT：值内联在偏移字段的高/低 2 字节
            return ReadUInt16(data, entry.Offset + 8, little);
        }

        return ReadInt32(data, entry.Offset + 8, little);
    }

    private static TiffValues GetValues(ReadOnlySpan<byte> data, Dictionary<ushort, (int Offset, int Count, int Type)> tags, ushort tag, bool little)
    {
        if (!tags.TryGetValue(tag, out var entry)) return default;

        var count = entry.Count;
        if (count <= 0 || count > 65536) return default;
        var elementSize = entry.Type switch
        {
            1 or 2 or 6 or 7 => 1,
            3 or 8 => 2,
            4 or 9 => 4,
            _ => 0,
        };
        if (elementSize == 0) return default;

        var byteCount = count * elementSize;
        if ((long)count * elementSize <= 4)
        {
            return new TiffValues(data.Slice(entry.Offset + 8, byteCount), elementSize, little);
        }

        var valueOffset = ReadInt32(data, entry.Offset + 8, little);
        if (valueOffset < 0 || valueOffset > data.Length || (long)valueOffset + byteCount > data.Length) return default;
        return new TiffValues(data.Slice(valueOffset, byteCount), elementSize, little);
    }

    private static ushort ReadUInt16(ReadOnlySpan<byte> data, int offset, bool little) =>
        little
            ? (ushort)(data[offset] | data[offset + 1] << 8)
            : (ushort)(data[offset] << 8 | data[offset + 1]);

    private static int ReadInt32(ReadOnlySpan<byte> data, int offset, bool little) =>
        little
            ? data[offset] | data[offset + 1] << 8 | data[offset + 2] << 16 | data[offset + 3] << 24
            : data[offset] << 24 | data[offset + 1] << 16 | data[offset + 2] << 8 | data[offset + 3];
}
