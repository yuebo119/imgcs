namespace ImgCs;

/// <summary>
/// 首版支持的图像格式。值显式固定，序列化与配置读写不受枚举重排影响。
/// </summary>
public enum ImageFormat : byte
{
    /// <summary>无法识别的输入。</summary>
    Unknown = 0,

    Jpeg = 1,

    Png = 2,

    Gif = 3,

    Bmp = 4,

    Tiff = 5,

    Webp = 6,

    Qoi = 7,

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
