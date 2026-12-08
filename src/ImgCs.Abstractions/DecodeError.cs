namespace ImgCs;

/// <summary>
/// 解码失败原因。可恢复失败一律返回 <c>false</c> 并写本枚举，不用异常表达。
/// </summary>
public enum DecodeError : byte
{
    /// <summary>成功，无错误。</summary>
    None = 0,

    /// <summary>前缀魔数不匹配任何已知格式。</summary>
    InvalidSignature = 1,

    /// <summary>输入在结构声明完成前结束。</summary>
    Truncated = 2,

    /// <summary>结构完整但内容非法：越界索引、非法熵码、校验和不符等。</summary>
    InvalidData = 3,

    /// <summary>格式合法但本库首版不支持（算术编码、CMYK、12 位、动画等）。</summary>
    UnsupportedFeature = 4,

    /// <summary>声明的尺寸超过边长或像素总量上限（见 perf-budgets.md 第 1 节）。</summary>
    DimensionTooLarge = 5,

    /// <summary>调用方目标缓冲不足以容纳整幅图像。</summary>
    DestinationTooSmall = 6,

    /// <summary>头部信息可读，但图像数据缺失或不足。</summary>
    Incomplete = 7,

    /// <summary>调用方通过 <see cref="DecodeOptions.CancellationToken"/> 取消了操作；不产出半成品（ADR-035）。</summary>
    Cancelled = 8,

    /// <summary>格式合法但使用算术编码熵流（JPEG 的 SOF9），当前不支持（ADR-035）。</summary>
    UnsupportedArithmeticCoding = 9,

    /// <summary>格式合法但位深为 12 位（JPEG 的 SOF 精度字段），当前不支持（ADR-035）。</summary>
    UnsupportedBitDepth12 = 10,

    /// <summary>格式合法但分量数当前不支持（如 JPEG 的 3 分量以外的非灰度非 CMYK 组合，ADR-035）。</summary>
    UnsupportedComponentCount = 11,
}
