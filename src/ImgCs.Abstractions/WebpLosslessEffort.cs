namespace ImgCs;

/// <summary>WebP 无损编码 effort 档位（ADR-035，对应 IR-18）。</summary>
public enum WebpLosslessEffort : byte
{
    /// <summary>单遍：固定预测模式，不做预测模式尝试与代价比较。</summary>
    Fast = 0,

    /// <summary>现有行为（默认）：单模式预测与现有匹配深度。</summary>
    Default = 1,

    /// <summary>逐块尝试多种预测模式按代价选优，并加深 LZ77 匹配搜索。</summary>
    High = 2,
}
