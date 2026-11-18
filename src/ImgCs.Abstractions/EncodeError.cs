namespace ImgCs;

/// <summary>
/// 编码失败原因。可恢复失败返回 <c>false</c> 并写本枚举。
/// </summary>
public enum EncodeError : byte
{
    None = 0,

    /// <summary>该格式首版不提供编码方向（如 WebP 有损，见 D-07）。</summary>
    UnsupportedFormat = 1,

    /// <summary>输入参数组合不在该格式支持的能力内。</summary>
    UnsupportedFeature = 2,

    /// <summary>宽度、高度或步长非法。</summary>
    InvalidArgument = 3,

    /// <summary>尺寸超过边长或像素总量上限。</summary>
    DimensionTooLarge = 4,

    /// <summary>目标缓冲不足；<c>bytesWritten</c> 返回所需大小（两段式调用）。</summary>
    BufferTooSmall = 5,

    /// <summary>编码器内部约束不满足，属调用方无法修复的情形。</summary>
    CannotEncode = 6,
}
