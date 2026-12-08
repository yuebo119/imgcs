namespace ImgCs;

/// <summary>
/// 编码时元数据的写回策略（ADR-035，对应 IR-09）。默认 <see cref="KeepAll"/>，
/// 与 <see cref="ImageMetadata.Empty"/> 组合时产物与不带元数据选项时逐字节一致。
/// </summary>
public enum MetadataPolicy : byte
{
    /// <summary>全部写回（默认）。</summary>
    KeepAll = 0,

    /// <summary>剥离定位信息：EXIF 的 GPS IFD 指针置 0，删除 XMP 中的 <c>exif:GPS*</c> 行；其余标签保留。</summary>
    StripLocation = 1,

    /// <summary>全部丢弃，不写任何元数据块。</summary>
    StripAll = 2,
}
