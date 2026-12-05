namespace ImgCs;

/// <summary>
/// 编码失败原因。可恢复失败返回 <c>false</c> 并写本枚举。
/// 通用概念与 DecodeError、ProcessingError 取同一数值（ADR-024）：
/// UnsupportedFeature = 4、DimensionTooLarge = 5、DestinationTooSmall = 6、InvalidArgument = 8。
/// 层专属值（CannotEncode = 9）追加在其后。
/// </summary>
public enum EncodeError : byte
{
    /// <summary>成功，无错误。</summary>
    None = 0,

    /// <summary>输入参数组合不在该格式支持的能力内。</summary>
    UnsupportedFeature = 4,

    /// <summary>尺寸超过边长或像素总量上限。</summary>
    DimensionTooLarge = 5,

    /// <summary>目标缓冲不足；<c>bytesWritten</c> 返回所需大小（两段式调用）。原 BufferTooSmall，与解码侧同义项统一命名。</summary>
    DestinationTooSmall = 6,

    /// <summary>宽度、高度或步长非法。</summary>
    InvalidArgument = 8,

    /// <summary>编码器内部约束不满足，属调用方无法修复的情形。</summary>
    CannotEncode = 9,
}
