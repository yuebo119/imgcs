namespace ImgCs;

/// <summary>
/// 编码时被跳过或调整的元数据项（ADR-035，IR-02）。默认 <see cref="None"/>；
/// 通过 <c>ImageCodec.LastEncodeWarnings</c> 观察最近一次编码的警告（同线程）。
/// </summary>
[Flags]
public enum EncodeWarning
{
    /// <summary>无警告。</summary>
    None = 0,

    /// <summary>ICC 的声明色彩空间与输出不一致（CMYK 或灰度写入 RGB 产物），已跳过该 profile。</summary>
    IccSkippedColorSpace = 1,

    /// <summary>EXIF 块超过容器单段上限，已跳过。</summary>
    ExifTooLarge = 2,

    /// <summary>XMP 块超过容器单段上限，已跳过。</summary>
    XmpTooLarge = 4,

    /// <summary>ICC 块数量或单段长度超出容器限制，已跳过。</summary>
    IccTooLarge = 8,
}
