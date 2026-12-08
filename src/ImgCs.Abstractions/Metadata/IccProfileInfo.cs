namespace ImgCs;

/// <summary>
/// ICC profile 的 header 摘要（ADR-035，对应 IR-10）。只读 header 128 字节，
/// 不做色彩转换、CMM 与完整校验；完整 profile 的原始字节由 <c>TryReadMetadata</c> 透传。
/// </summary>
public readonly struct IccProfileInfo : IEquatable<IccProfileInfo>
{
    /// <summary>构造摘要；<paramref name="description"/> 为 null 表示无描述标签。</summary>
    public IccProfileInfo(bool isValid, IccColorSpace colorSpace, string? description)
    {
        IsValid = isValid;
        ColorSpace = colorSpace;
        Description = description;
    }

    /// <summary>无效摘要：<see cref="IsValid"/> 为 false，色彩空间 <see cref="IccColorSpace.Unknown"/>。</summary>
    public static IccProfileInfo Invalid => default;

    /// <summary>header 是否完整且声明字段合法（长度、字节序标记、色彩空间签名）。</summary>
    public bool IsValid { get; }

    /// <summary>色彩空间；无效或未识别时为 <see cref="IccColorSpace.Unknown"/>。</summary>
    public IccColorSpace ColorSpace { get; }

    /// <summary>profile 描述（<c>desc</c> 或 <c>mluc</c> 标签）；无描述时为 <c>null</c>。</summary>
    public string? Description { get; }

    /// <inheritdoc/>
    public bool Equals(IccProfileInfo other) =>
        IsValid == other.IsValid && ColorSpace == other.ColorSpace && string.Equals(Description, other.Description, StringComparison.Ordinal);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is IccProfileInfo other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(IsValid, ColorSpace, Description);

    /// <summary>逐字段相等。</summary>
    public static bool operator ==(IccProfileInfo left, IccProfileInfo right) => left.Equals(right);

    /// <summary>逐字段不等。</summary>
    public static bool operator !=(IccProfileInfo left, IccProfileInfo right) => !left.Equals(right);

    /// <inheritdoc/>
    public override string ToString() =>
        IsValid ? $"icc {ColorSpace} desc={Description ?? "-"}" : "icc invalid";
}
