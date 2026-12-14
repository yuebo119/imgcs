// TIFF 标签值读取（SHORT/LONG/LONG8 的内联与偏移分支）。从 TiffParser.cs 拆出（file-size 门禁），逻辑未变。
namespace ImgCs.Codecs.Tiff;

internal static partial class TiffParser
{
    private static bool TryGetInt(ReadOnlySpan<byte> data, Dictionary<ushort, (int Offset, int Count, int Type)> tags, ushort tag, TiffLayout layout, out int value, out DecodeError error)
    {
        value = 0;
        error = DecodeError.None;
        if (!tags.TryGetValue(tag, out var entry))
        {
            // 必需标签缺失按内容非法处理：调用方只看到 false 时不能把错误码留在 None。
            error = DecodeError.InvalidData;
            return false;
        }

        value = GetIntValue(data, entry, layout);
        return true;
    }

    private static int GetIntValue(ReadOnlySpan<byte> data, (int Offset, int Count, int Type) entry, TiffLayout layout)
    {
        var valueOffset = entry.Offset + layout.ValueFieldOffset;
        if (entry.Type == 3)
        {
            // SHORT：值内联在值字段的前 2 字节
            return ReadUInt16(data, valueOffset, layout.LittleEndian);
        }

        // LONG(4) 与 LONG8(16)：BigTIFF 用 8 字节读，经典用 4 字节。
        if (layout.IsBigTiff)
        {
            // 审计修复（2026-12-14）：LONG8 标量曾直接 (int) 截断，超大值别名成合法小值。
            // 单缓冲解码下文件长度不超过 int，超出 int 范围的值必然越界，饱和为边界值
            // 让下游的 >0 / 边长 / 面积校验统一拒绝，不再静默别名。
            var wide = ReadInt64(data, valueOffset, layout.LittleEndian);
            return wide < 0 ? -1 : wide > int.MaxValue ? int.MaxValue : (int)wide;
        }

        return ReadInt32(data, valueOffset, layout.LittleEndian);
    }

    private static TiffValues GetValues(ReadOnlySpan<byte> data, Dictionary<ushort, (int Offset, int Count, int Type)> tags, ushort tag, TiffLayout layout)
    {
        if (!tags.TryGetValue(tag, out var entry)) return default;
        var little = layout.LittleEndian;

        var count = entry.Count;
        // 审计修复（2026-12-14）：去掉 65536 硬顶（合法大平铺与 16 位调色板被误拒），
        // 改为按数据长度界校验；TiffValues 是切片视图，不产分配。
        if (count <= 0) return default;
        var elementSize = entry.Type switch
        {
            1 or 2 or 6 or 7 => 1,
            3 or 8 => 2,
            4 or 9 or 11 => 4,
            16 or 17 or 18 => 8, // LONG8 / SLONG8 / IFD8（BigTIFF）
            _ => 0,
        };
        if (elementSize == 0) return default;

        var byteCountLong = (long)count * elementSize;
        if (byteCountLong > int.MaxValue || byteCountLong > data.Length) return default;
        var byteCount = (int)byteCountLong;
        var valueField = entry.Offset + layout.ValueFieldOffset;

        // 值总字节数不超过值字段宽度时内联在条目内（经典 4 字节，BigTIFF 8 字节）。
        if (byteCountLong <= layout.ValueFieldSize)
        {
            return new TiffValues(data.Slice(valueField, byteCount), elementSize, little);
        }

        var valueOffset = layout.IsBigTiff ? ReadInt64(data, valueField, little) : ReadInt32(data, valueField, little);
        if (valueOffset < 0 || valueOffset > data.Length || valueOffset + byteCountLong > data.Length) return default;
        return new TiffValues(data.Slice((int)valueOffset, byteCount), elementSize, little);
    }

    private static ushort ReadUInt16(ReadOnlySpan<byte> data, int offset, bool little) =>
        little
            ? (ushort)(data[offset] | data[offset + 1] << 8)
            : (ushort)(data[offset] << 8 | data[offset + 1]);

    private static int ReadInt32(ReadOnlySpan<byte> data, int offset, bool little) =>
        little
            ? data[offset] | data[offset + 1] << 8 | data[offset + 2] << 16 | data[offset + 3] << 24
            : data[offset] << 24 | data[offset + 1] << 16 | data[offset + 2] << 8 | data[offset + 3];

    /// <summary>BigTIFF 的 64 位偏移字段。</summary>
    private static long ReadInt64(ReadOnlySpan<byte> data, int offset, bool little)
    {
        if (little)
        {
            var low = (uint)ReadInt32(data, offset, true);
            var high = (uint)ReadInt32(data, offset + 4, true);
            return (long)(((ulong)high << 32) | low);
        }

        var highBig = (uint)ReadInt32(data, offset, false);
        var lowBig = (uint)ReadInt32(data, offset + 4, false);
        return (long)(((ulong)highBig << 32) | lowBig);
    }
}
