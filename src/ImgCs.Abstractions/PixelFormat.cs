namespace ImgCs;

/// <summary>解码输出像素布局。默认 <see cref="Rgba32"/>，其行为与旧版本一致（零拷贝直写）。</summary>
public enum PixelFormat : byte
{
    /// <summary>每像素 4 字节，R、G、B、A 顺序。默认。</summary>
    Rgba32 = 0,

    /// <summary>每像素 4 字节，B、G、R、A 顺序。</summary>
    Bgra32 = 1,

    /// <summary>每像素 3 字节，R、G、B 顺序，丢弃 alpha。</summary>
    Rgb24 = 2,

    /// <summary>每像素 3 字节，B、G、R 顺序，丢弃 alpha。</summary>
    Bgr24 = 3,

    /// <summary>每像素 1 字节灰度（取 R 通道）。</summary>
    Gray8 = 4,

    /// <summary>
    /// 每像素 8 字节，R、G、B、A 各 16 位无符号整数，小端序（ADR-018）。
    /// 用于保留 16 位源的精度；8 位源按 <c>v * 257</c> 升位（0..255 精确映射到 0..65535 全范围）。
    /// </summary>
    Rgba64 = 5,

    /// <summary>每像素 6 字节，R、G、B 各 16 位无符号整数，小端序，丢弃 alpha（ADR-018）。</summary>
    Rgb48 = 6,

    /// <summary>每像素 2 字节，单通道 16 位无符号整数，小端序（ADR-018）。</summary>
    Gray16 = 7,
}
