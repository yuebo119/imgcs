namespace ImgCs;

/// <summary>解码选项。当前阶段只包含安全上限，默认行为与旧重载一致。</summary>
public sealed class DecodeOptions
{
    public static DecodeOptions Default { get; } = new();

    private DecodeLimits _limits = DecodeLimits.Default;

    /// <summary>解码安全上限，只能收紧项目硬限制。</summary>
    public DecodeLimits Limits
    {
        get => _limits;
        init => _limits = value ?? throw new ArgumentNullException(nameof(value));
    }
}
