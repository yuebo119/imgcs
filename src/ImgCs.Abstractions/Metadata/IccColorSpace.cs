namespace ImgCs;

/// <summary>ICC profile 声明的色彩空间（ADR-035，对应 IR-10）。</summary>
public enum IccColorSpace : byte
{
    /// <summary>无法判定或 profile 无效。</summary>
    Unknown = 0,

    /// <summary>RGB（header 签名 <c>RGB </c>）。</summary>
    Rgb = 1,

    /// <summary>CMYK（header 签名 <c>CMYK</c>）。</summary>
    Cmyk = 2,

    /// <summary>灰度（header 签名 <c>GRAY</c>）。</summary>
    Gray = 3,
}
