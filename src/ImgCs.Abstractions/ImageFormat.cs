namespace ImgCs;

/// <summary>
/// 首版支持的图像格式。值显式固定，序列化与配置读写不受枚举重排影响。
/// </summary>
public enum ImageFormat : byte
{
    /// <summary>无法识别的输入。</summary>
    Unknown = 0,

    /// <summary>JPEG（基线顺序、标准 Huffman 表）。</summary>
    Jpeg = 1,

    /// <summary>PNG（非隔行与 Adam7、8 位与 16 位、可选有损调色板）。</summary>
    Png = 2,

    /// <summary>GIF（87a/89a，静态与多帧）。</summary>
    Gif = 3,

    /// <summary>BMP（24/32 位与 8 位调色板）。</summary>
    Bmp = 4,

    /// <summary>TIFF（条带与平铺、多页、Deflate/LZW、浮点）。</summary>
    Tiff = 5,

    /// <summary>WebP（有损 VP8、无损 VP8L、无损 alpha）。</summary>
    Webp = 6,

    /// <summary>QOI（Quite OK Image）。</summary>
    Qoi = 7,

    /// <summary>TGA（未压缩与 RLE）。</summary>
    Tga = 8,

    /// <summary>Netpbm 家族：P1 至 P6（位图、灰度、RGB）。</summary>
    Pbm = 9,

    /// <summary>Windows 图标容器（内嵌 PNG 或 DIB 条目）。</summary>
    Ico = 10,

    /// <summary>Windows 光标容器（与 ICO 同构，条目含热点）。</summary>
    Cur = 11,

    /// <summary>Windows 动画图标容器（RIFF/ACON，首版只解首帧）。</summary>
    Ani = 12,

    /// <summary>OpenEXR 浮点 HDR 格式（scanline、RGBA half/float）。</summary>
    Exr = 13,
}
