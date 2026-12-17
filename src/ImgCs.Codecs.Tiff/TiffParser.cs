// TIFF IFD 解析（TIFF 6.0）：标签读取、类型处理、多页/BigTIFF；Orientation 作为元数据由 TiffMetadata 读取。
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
                // BigTIFF 的 LONG8 / SLONG8 / IFD8。单缓冲解码下偏移不超过 int；
                // 审计修复（2026-12-14）：超界值饱和而非截断，让使用处的文件界校验拒绝，
                // 不再把 2^32+16 别名成 16 读错数据。
                8 => SaturateWide(_littleEndian
                    ? BinaryPrimitives.ReadInt64LittleEndian(_data.Slice(offset, 8))
                    : BinaryPrimitives.ReadInt64BigEndian(_data.Slice(offset, 8))),
                _ => 0,
            };
        }
    }

    /// <summary>64 位值收敛到 int：负值取 -1，超界取 int.MaxValue，界内原样（饱和而非截断）。</summary>
    private static int SaturateWide(long value) =>
        value < 0 ? -1 : value > int.MaxValue ? int.MaxValue : (int)value;
}

internal ref struct TiffPlan
{
    public bool LittleEndian;

    /// <summary>是否 BigTIFF（魔数 43，ADR-020）。</summary>
    public bool IsBigTiff;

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

internal static partial class TiffParser
{
    public static bool TryParse(ReadOnlySpan<byte> data, out TiffPlan plan, out DecodeError error) =>
        TryParsePage(data, pageIndex: 0, requireSinglePage: true, out plan, out error);

    /// <summary>
    /// <summary>
    /// 页链遍历（P0-A10）：沿 next IFD 走到链尾返回页数。visited 集合防环，
    /// 每页只走一次（逐页重解析在环状链下是 O(n²) 且无界）。
    /// </summary>
    internal static bool TryWalkIfdChain(ReadOnlySpan<byte> data, out int pageCount, out DecodeError error)
    {
        pageCount = 0;
        error = DecodeError.None;
        if (data.Length < 8) { error = DecodeError.Truncated; return false; }

        var little = data[0] == (byte)'I' && data[1] == (byte)'I';
        var magic = ReadUInt16(data, 2, little);
        if (!TiffLayout.TryCreate(little, magic, out var layout)) { error = DecodeError.InvalidData; return false; }
        if (data.Length < layout.HeaderSize) { error = DecodeError.Truncated; return false; }

        var offset = layout.IsBigTiff ? ReadInt64(data, 8, little) : ReadInt32(data, 4, little);
        if (offset <= 0 || offset > data.Length - layout.EntryCountSize) { error = DecodeError.Truncated; return false; }

        var visited = new HashSet<long>();
        while (offset > 0)
        {
            if (!visited.Add(offset))
            {
                error = DecodeError.InvalidData; // 环状 IFD 链
                return false;
            }

            if (pageCount >= MaxPageCount) { error = DecodeError.InvalidData; return false; }
            if (offset > data.Length - layout.EntryCountSize) { error = DecodeError.Truncated; return false; }
            var count = layout.IsBigTiff ? ReadInt64(data, (int)offset, little) : ReadUInt16(data, (int)offset, little);
            if (count <= 0 || count > 1024 * 1024) { error = DecodeError.InvalidData; return false; }

            var nextPosition = offset + layout.EntryCountSize + count * layout.EntrySize;
            if (nextPosition < 0 || nextPosition > data.Length - layout.NextIfdSize) { error = DecodeError.Truncated; return false; }
            pageCount++;
            offset = layout.IsBigTiff ? ReadInt64(data, (int)nextPosition, little) : ReadInt32(data, (int)nextPosition, little);
            if (offset < 0) { error = DecodeError.InvalidData; return false; }
        }

        return pageCount > 0;
    }

    private const int MaxPageCount = 65536;

    public static bool TryParsePage(
        ReadOnlySpan<byte> data,
        int pageIndex,
        bool requireSinglePage,
        out TiffPlan plan,
        out DecodeError error,
        bool infoOnly = false)
    {
        plan = default;
        error = DecodeError.None;

        if (data.Length < 8) { error = DecodeError.Truncated; return false; }

        var little = data[0] == (byte)'I' && data[1] == (byte)'I';
        var big = data[0] == (byte)'M' && data[1] == (byte)'M';
        if (!little && !big) { error = DecodeError.InvalidSignature; return false; }

        // ADR-020：魔数 42 为经典 TIFF，43 为 BigTIFF。两者的 IFD 结构差异收敛到 TiffLayout。
        var magic = ReadUInt16(data, 2, little);
        if (!TiffLayout.TryCreate(little, magic, out var layout))
        {
            error = DecodeError.InvalidData;
            return false;
        }

        plan.LittleEndian = little;
        plan.IsBigTiff = layout.IsBigTiff;

        if (data.Length < layout.HeaderSize) { error = DecodeError.Truncated; return false; }

        var ifdOffset = layout.IsBigTiff ? ReadInt64(data, 8, little) : ReadInt32(data, 4, little);
        if (ifdOffset <= 0 || ifdOffset > data.Length - layout.EntryCountSize) { error = DecodeError.Truncated; return false; }

        // 沿 next IFD 链走到目标页。
        if (pageIndex < 0 || pageIndex >= MaxPageCount) { error = DecodeError.InvalidData; return false; }
        for (var page = 0; page < pageIndex; page++)
        {
            if (ifdOffset <= 0 || ifdOffset > data.Length - layout.EntryCountSize) { error = DecodeError.Truncated; return false; }
            var countAtPage = layout.IsBigTiff ? ReadInt64(data, (int)ifdOffset, little) : ReadUInt16(data, (int)ifdOffset, little);
            // 负计数/溢出回绕不得放行：先拒 <=0（与 TryWalkIfdChain 的 count<=0 同口径），再查上界。
            if (countAtPage <= 0 || countAtPage > 1024 * 1024 || ifdOffset + layout.EntryCountSize + countAtPage * layout.EntrySize + layout.NextIfdSize > data.Length)
            {
                error = DecodeError.InvalidData;
                return false;
            }

            var nextPosition = (int)(ifdOffset + layout.EntryCountSize + countAtPage * layout.EntrySize);
            var next = layout.IsBigTiff ? ReadInt64(data, nextPosition, little) : ReadInt32(data, nextPosition, little);
            if (next <= 0 || next > data.Length - layout.EntryCountSize)
            {
                // 页索引越界（链已结束）。
                error = DecodeError.InvalidData;
                return false;
            }

            ifdOffset = next;
        }

        var entryCount = layout.IsBigTiff ? ReadInt64(data, (int)ifdOffset, little) : ReadUInt16(data, (int)ifdOffset, little);
        if (entryCount < 0 || entryCount == 0 || entryCount > 1024 * 1024 ||
            ifdOffset + layout.EntryCountSize + entryCount * layout.EntrySize + layout.NextIfdSize > data.Length)
        {
            error = DecodeError.Truncated;
            return false;
        }

        var tags = new Dictionary<ushort, (int Offset, int Count, int Type)>();
        for (var i = 0; i < entryCount; i++)
        {
            var offset = (int)(ifdOffset + layout.EntryCountSize + i * layout.EntrySize);
            var tag = ReadUInt16(data, offset, little);
            var type = ReadUInt16(data, offset + 2, little);
            var count = layout.IsBigTiff ? ReadInt64(data, offset + 4, little) : ReadInt32(data, offset + 4, little);
            if (count < 0 || count > int.MaxValue) { error = DecodeError.InvalidData; return false; }
            // TP16/P2-G10：重复标签静默后写胜改为显式拒绝（TIFF 规范要求标签唯一）。
            if (!tags.TryAdd(tag, (offset, (int)count, type))) { error = DecodeError.InvalidData; return false; }
        }

        if (infoOnly)
        {
            // ADR-037：流式 Identify 的缓冲只含头部前缀，外部标签值数组超出前缀按截断处理；
            // 完整数据的严格范围校验由解码路径与非流式读取承担。
            foreach (var entry in tags.Values)
            {
                var elementSize = entry.Type switch
                {
                    1 or 2 or 6 or 7 => 1,
                    3 or 8 => 2,
                    4 or 9 or 11 => 4,
                    16 or 17 or 18 => 8,
                    _ => 0,
                };
                if (elementSize == 0 || entry.Count <= 0) continue;
                var byteCount = (long)entry.Count * elementSize;
                if (byteCount <= layout.ValueFieldSize) continue;
                var valueField = entry.Offset + layout.ValueFieldOffset;
                var valueOffset = layout.IsBigTiff ? ReadInt64(data, valueField, little) : ReadInt32(data, valueField, little);
                if (valueOffset < 0 || valueOffset > data.Length || valueOffset + byteCount > data.Length)
                {
                    error = DecodeError.Truncated;
                    return false;
                }
            }
        }

        // 单页入口遇到多页直接拒绝，保持既有语义；多页入口允许。
        var nextIfdPosition = (int)(ifdOffset + layout.EntryCountSize + entryCount * layout.EntrySize);
        var nextIfdLong = layout.IsBigTiff ? ReadInt64(data, nextIfdPosition, little) : ReadInt32(data, nextIfdPosition, little);
        // TP16/P2-G10：BigTIFF nextIfd 超 int 范围时拒绝而非截断。
        if (nextIfdLong > int.MaxValue) { error = DecodeError.InvalidData; return false; }
        var nextIfd = (int)nextIfdLong;
        if (requireSinglePage && nextIfd != 0) { error = DecodeError.UnsupportedFeature; return false; }

        if (!TryGetInt(data, tags, 256, layout, out var width, out error)) return false;
        if (!TryGetInt(data, tags, 257, layout, out var height, out error)) return false;
        if (width <= 0 || height <= 0) { error = DecodeError.InvalidData; return false; }
        if (!ImageSizeLimits.IsValidAboveDefault(width, height)) { error = DecodeError.DimensionTooLarge; return false; }
        plan.Width = width;
        plan.Height = height;

        var bits = GetValues(data, tags, 258, layout);
        var firstBits = bits.Length > 0 ? bits[0] : 1;
        plan.BitsPerSample = firstBits;
        for (var i = 1; i < bits.Length; i++)
        {
            if (bits[i] != firstBits) { error = DecodeError.UnsupportedFeature; return false; }
        }

        if (plan.BitsPerSample is not (8 or 16 or 32)) { error = DecodeError.UnsupportedFeature; return false; }

        var sampleFormats = GetValues(data, tags, 339, layout);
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

        plan.SamplesPerPixel = TryGetInt(data, tags, 277, layout, out var samples, out _) ? samples : 1;
        plan.Compression = TryGetInt(data, tags, 259, layout, out var compression, out _) ? compression : 1;
        plan.Photometric = TryGetInt(data, tags, 262, layout, out var photometric, out _) ? photometric : 2;
        plan.Predictor = TryGetInt(data, tags, 317, layout, out var predictor, out _) ? predictor : 1;
        plan.PlanarConfiguration = TryGetInt(data, tags, 284, layout, out var planar, out _) ? planar : 1;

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

        var extraSamples = GetValues(data, tags, 338, layout);
        if (extraSamples.Length > 0)
        {
            plan.HasAlpha = true;
            plan.AlphaAssociated = extraSamples[0] == 1;
        }

        if (plan.Photometric == 3)
        {
            var colorMap = GetValues(data, tags, 320, layout);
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

            plan.TileWidth = GetIntValue(data, tileWidthEntry, layout);
            plan.TileLength = GetIntValue(data, tileLengthEntry, layout);
            plan.TileOffsets = GetValues(data, tags, 324, layout);
            plan.TileByteCounts = GetValues(data, tags, 325, layout);
            if (plan.TileWidth <= 0 || plan.TileLength <= 0 || plan.TileOffsets.Length == 0 || plan.TileOffsets.Length != plan.TileByteCounts.Length)
            {
                error = DecodeError.InvalidData;
                return false;
            }

            if (plan.TileWidth % 16 != 0) { error = DecodeError.InvalidData; return false; }

            // 平铺声明尺寸上限：固定平铺尺寸大于图像是合法的（37×21 图配 64×64 平铺是常规写法），
            // 但平铺不得与图像规模脱钩放大。判据取 max(图像面积, 1M 像素)：1M 覆盖 256×256 等
            // 标准平铺配微型图，16×8388608 这类 GB 级声明（1.3 亿像素）仍被拒。
            const long MinTileAreaAllowance = 1 << 20;
            var imageArea = (long)plan.Width * plan.Height;
            if ((long)plan.TileWidth * plan.TileLength > Math.Max(imageArea, MinTileAreaAllowance))
            {
                error = DecodeError.InvalidData;
                return false;
            }
        }
        else
        {
            plan.StripOffsets = GetValues(data, tags, 273, layout);
            plan.StripByteCounts = GetValues(data, tags, 279, layout);
            if (plan.StripOffsets.Length == 0 || plan.StripOffsets.Length != plan.StripByteCounts.Length)
            {
                error = DecodeError.InvalidData;
                return false;
            }

            plan.RowsPerStrip = TryGetInt(data, tags, 278, layout, out var rows, out _) && rows > 0 ? Math.Min(rows, plan.Height) : plan.Height;

            // 条带数必须覆盖 ceil(height / RowsPerStrip)：声明高 10000 只给 1 条带时，
            // 解码器会解码成功但底部保持未初始化（目标全写不成立）。多于所需是合法边界。
            var requiredStrips = (plan.Height + plan.RowsPerStrip - 1) / plan.RowsPerStrip;
            if (plan.StripOffsets.Length < requiredStrips)
            {
                error = DecodeError.InvalidData;
                return false;
            }
        }

        for (var i = 0; i < plan.StripOffsets.Length; i++)
        {
            var offset = plan.StripOffsets[i];
            if (offset < 0 || (!infoOnly && offset > data.Length)) { error = DecodeError.InvalidData; return false; }
        }

        for (var i = 0; i < plan.TileOffsets.Length; i++)
        {
            var offset = plan.TileOffsets[i];
            if (offset < 0 || (!infoOnly && offset > data.Length)) { error = DecodeError.InvalidData; return false; }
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
}
