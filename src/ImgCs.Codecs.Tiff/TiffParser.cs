// TIFF IFD 解析（TIFF 6.0）：标签读取、类型处理、多页/BigTIFF/Orientation 拒绝。
namespace ImgCs.Codecs.Tiff;

internal sealed class TiffFile
{
    public bool LittleEndian;
    public int Width;
    public int Height;
    public int BitsPerSample;
    public int SamplesPerPixel;
    public int Compression;
    public int Photometric;
    public int Predictor = 1;
    public int PlanarConfiguration = 1;
    public bool HasAlpha;
    public bool AlphaAssociated;
    public int Orientation = 1;

    public int[] StripOffsets = [];
    public int[] StripByteCounts = [];
    public int RowsPerStrip;

    public int TileWidth;
    public int TileLength;
    public int[] TileOffsets = [];
    public int[] TileByteCounts = [];

    public ushort[]? ColorMap;
}

internal static class TiffParser
{
    public static bool TryParse(ReadOnlySpan<byte> data, out TiffFile file, out DecodeError error)
    {
        file = new TiffFile();
        error = DecodeError.None;

        if (data.Length < 8) { error = DecodeError.Truncated; return false; }

        var little = data[0] == (byte)'I' && data[1] == (byte)'I';
        var big = data[0] == (byte)'M' && data[1] == (byte)'M';
        if (!little && !big) { error = DecodeError.InvalidSignature; return false; }
        file.LittleEndian = little;

        var magic = ReadUInt16(data, 2, little);
        if (magic == 43) { error = DecodeError.UnsupportedFeature; return false; } // BigTIFF
        if (magic != 42) { error = DecodeError.InvalidData; return false; }

        var ifdOffset = ReadInt32(data, 4, little);
        if (ifdOffset <= 0 || (long)ifdOffset + 2 > data.Length) { error = DecodeError.Truncated; return false; }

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

        // 多页：next IFD 非零即多页，首版显式拒绝。
        var nextIfd = ReadInt32(data, ifdOffset + 2 + entryCount * 12, little);
        if (nextIfd != 0) { error = DecodeError.UnsupportedFeature; return false; }

        if (!TryGetInt(data, tags, 256, little, out var width, out error)) return false;
        if (!TryGetInt(data, tags, 257, little, out var height, out error)) return false;
        if (width <= 0 || height <= 0) { error = DecodeError.InvalidData; return false; }
        if (!DecodeOptions.Default.IsValid(width, height)) { error = DecodeError.DimensionTooLarge; return false; }
        file.Width = width;
        file.Height = height;

        var bits = GetIntArray(data, tags, 258, little);
        var firstBits = bits.Length > 0 ? bits[0] : 1;
        file.BitsPerSample = firstBits;
        for (var i = 1; i < bits.Length; i++)
        {
            if (bits[i] != firstBits) { error = DecodeError.UnsupportedFeature; return false; }
        }

        if (file.BitsPerSample is not (8 or 16)) { error = DecodeError.UnsupportedFeature; return false; }

        file.SamplesPerPixel = TryGetInt(data, tags, 277, little, out var samples, out _) ? samples : 1;
        file.Compression = TryGetInt(data, tags, 259, little, out var compression, out _) ? compression : 1;
        file.Photometric = TryGetInt(data, tags, 262, little, out var photometric, out _) ? photometric : 2;
        file.Predictor = TryGetInt(data, tags, 317, little, out var predictor, out _) ? predictor : 1;
        file.PlanarConfiguration = TryGetInt(data, tags, 284, little, out var planar, out _) ? planar : 1;
        file.Orientation = TryGetInt(data, tags, 274, little, out var orientation, out _) ? orientation : 1;

        if (file.Orientation != 1) { error = DecodeError.UnsupportedFeature; return false; }
        if (file.PlanarConfiguration != 1) { error = DecodeError.UnsupportedFeature; return false; }
        if (file.Predictor is not (1 or 2)) { error = DecodeError.UnsupportedFeature; return false; }
        if (file.Compression is not (1 or 5 or 8 or 32946 or 32773)) { error = DecodeError.UnsupportedFeature; return false; }
        if (file.Photometric is not (0 or 1 or 2 or 3)) { error = DecodeError.UnsupportedFeature; return false; }
        if (file.Photometric == 3 && file.SamplesPerPixel != 1) { error = DecodeError.InvalidData; return false; }

        if (file.SamplesPerPixel is < 1 or > 4) { error = DecodeError.UnsupportedFeature; return false; }
        if (file.Photometric == 2 && file.SamplesPerPixel < 3) { error = DecodeError.InvalidData; return false; }

        var extraSamples = GetIntArray(data, tags, 338, little);
        if (extraSamples.Length > 0)
        {
            file.HasAlpha = true;
            file.AlphaAssociated = extraSamples[0] == 1;
        }

        if (file.Photometric == 3)
        {
            var colorMap = GetIntArray(data, tags, 320, little);
            if (colorMap.Length < 3) { error = DecodeError.InvalidData; return false; }
            file.ColorMap = colorMap.Select(v => (ushort)v).ToArray();
        }

        if (tags.TryGetValue(322, out var tileWidthEntry))
        {
            if (!tags.TryGetValue(323, out var tileLengthEntry))
            {
                error = DecodeError.InvalidData;
                return false;
            }

            file.TileWidth = GetIntValue(data, tileWidthEntry, little);
            file.TileLength = GetIntValue(data, tileLengthEntry, little);
            file.TileOffsets = GetIntArray(data, tags, 324, little);
            file.TileByteCounts = GetIntArray(data, tags, 325, little);
            if (file.TileWidth <= 0 || file.TileLength <= 0 || file.TileOffsets.Length == 0 || file.TileOffsets.Length != file.TileByteCounts.Length)
            {
                error = DecodeError.InvalidData;
                return false;
            }

            if (file.TileWidth % 16 != 0) { error = DecodeError.InvalidData; return false; }
        }
        else
        {
            file.StripOffsets = GetIntArray(data, tags, 273, little);
            file.StripByteCounts = GetIntArray(data, tags, 279, little);
            if (file.StripOffsets.Length == 0 || file.StripOffsets.Length != file.StripByteCounts.Length)
            {
                error = DecodeError.InvalidData;
                return false;
            }

            file.RowsPerStrip = TryGetInt(data, tags, 278, little, out var rows, out _) && rows > 0 ? Math.Min(rows, file.Height) : file.Height;
        }

        foreach (var offset in file.StripOffsets.Concat(file.TileOffsets))
        {
            if (offset < 0 || offset > data.Length) { error = DecodeError.InvalidData; return false; }
        }

        foreach (var count in file.StripByteCounts.Concat(file.TileByteCounts))
        {
            if (count < 0) { error = DecodeError.InvalidData; return false; }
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

    private static int[] GetIntArray(ReadOnlySpan<byte> data, Dictionary<ushort, (int Offset, int Count, int Type)> tags, ushort tag, bool little)
    {
        if (!tags.TryGetValue(tag, out var entry)) return [];

        var count = entry.Count;
        if (count <= 0 || count > 65536) return [];
        var values = new int[count];
        var type = entry.Type;

        // 值内联规则：元素总字节数 ≤ 4 时直接存放在值字段。
        var inlineSize = type switch
        {
            1 or 2 or 6 or 7 => 1,
            3 or 8 => 2,
            4 or 9 => 4,
            _ => 0,
        };

        if (inlineSize > 0 && (long)count * inlineSize <= 4)
        {
            for (var i = 0; i < count; i++)
            {
                values[i] = type switch
                {
                    3 => ReadUInt16(data, entry.Offset + 8 + i * 2, little),
                    4 or 9 => ReadInt32(data, entry.Offset + 8 + i * 4, little),
                    _ => data[entry.Offset + 8 + i],
                };
            }

            return values;
        }

        var valueOffset = ReadInt32(data, entry.Offset + 8, little);
        if (valueOffset < 0 || valueOffset > data.Length) return [];

        var elementSize = type switch
        {
            1 or 2 or 6 or 7 => 1,
            3 or 8 => 2,
            4 or 9 => 4,
            _ => 0,
        };

        if (elementSize == 0 || valueOffset + count * elementSize > data.Length) return [];

        for (var i = 0; i < count; i++)
        {
            values[i] = type switch
            {
                3 => ReadUInt16(data, valueOffset + i * 2, little),
                4 or 9 => ReadInt32(data, valueOffset + i * 4, little),
                _ => data[valueOffset + i],
            };
        }

        return values;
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
