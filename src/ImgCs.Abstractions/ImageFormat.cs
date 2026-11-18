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
}
