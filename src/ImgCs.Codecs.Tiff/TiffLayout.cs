// TIFF 容器布局常量（ADR-020）：经典 TIFF 6.0 与 BigTIFF 的 IFD 结构差异集中在此，
// 解析器按 <see cref="TiffLayout"/> 读取，避免在每处调用点重复判断 isBigTiff。
namespace ImgCs.Codecs.Tiff;

/// <summary>
/// IFD 结构布局。两处差异决定全部读取路径：
/// 条目大小（12 vs 20 字节）、计数字段宽度（4 vs 8 字节）、值字段偏移（8 vs 12）。
/// </summary>
internal readonly struct TiffLayout
{
    private TiffLayout(bool littleEndian, bool isBigTiff)
    {
        LittleEndian = littleEndian;
        IsBigTiff = isBigTiff;
    }

    /// <summary>字节序标记是否为小端（II）。</summary>
    public readonly bool LittleEndian;

    /// <summary>是否 BigTIFF（魔数 43）。</summary>
    public readonly bool IsBigTiff;

    /// <summary>IFD 条目大小：经典 12 字节，BigTIFF 20 字节。</summary>
    public int EntrySize => IsBigTiff ? 20 : 12;

    /// <summary>IFD 条目数字段宽度：经典 2 字节，BigTIFF 8 字节。</summary>
    public int EntryCountSize => IsBigTiff ? 8 : 2;

    /// <summary>条目内值字段相对条目起点的偏移：经典 8（tag2+type2+count4），BigTIFF 12（tag2+type2+count8）。</summary>
    public int ValueFieldOffset => IsBigTiff ? 12 : 8;

    /// <summary>值字段宽度：经典 4 字节，BigTIFF 8 字节。小于等于该宽度的值内联在值字段内。</summary>
    public int ValueFieldSize => IsBigTiff ? 8 : 4;

    /// <summary>next IFD 偏移字段宽度：经典 4 字节，BigTIFF 8 字节。</summary>
    public int NextIfdSize => IsBigTiff ? 8 : 4;

    /// <summary>TIFF 头部长度：经典 8 字节，BigTIFF 16 字节（多出偏移宽度与保留各 2 字节）。</summary>
    public int HeaderSize => IsBigTiff ? 16 : 8;

    /// <summary>由字节序与魔数判定布局；魔数非 42/43 时返回 false。</summary>
    public static bool TryCreate(bool littleEndian, ushort magic, out TiffLayout layout)
    {
        if (magic is not (42 or 43))
        {
            layout = default;
            return false;
        }

        layout = new TiffLayout(littleEndian, magic == 43);
        return true;
    }
}
