namespace ImgCs;

/// <summary>
/// WebP 无损编码选项（ADR-035，对应 IR-18）。默认 <see cref="WebpLosslessEffort.Default"/>，
/// 产物与不带本选项时逐字节一致。
/// </summary>
public readonly struct WebpLosslessEncodeOptions
{
    private readonly WebpLosslessEffort? _effort;

    /// <summary>默认选项（等价于 <c>default</c>）：现有行为。</summary>
    public static WebpLosslessEncodeOptions Default => default;

    /// <summary>编码 effort，默认 <see cref="WebpLosslessEffort.Default"/>；未定义枚举值在 init 抛。</summary>
    public WebpLosslessEffort Effort
    {
        get => _effort ?? WebpLosslessEffort.Default;
        init
        {
            if (value is not (WebpLosslessEffort.Fast or WebpLosslessEffort.Default or WebpLosslessEffort.High))
            {
                throw new ArgumentOutOfRangeException(nameof(value), "Effort 取值未定义");
            }

            _effort = value;
        }
    }

    /// <summary>
    /// 要写回的元数据（ADR-035，IR-02）。默认 <see cref="ImageMetadata.Empty"/>：
    /// 不写任何元数据块，产物与不带本选项时逐字节一致；有元数据时容器升级为 VP8X。
    /// </summary>
    public ImageMetadata Metadata { get; init; }

    private readonly MetadataPolicy? _metadataPolicy;

    /// <summary>元数据写回策略，默认 <see cref="ImgCs.MetadataPolicy.KeepAll"/>；未定义枚举值在 init 抛。</summary>
    public MetadataPolicy MetadataPolicy
    {
        get => _metadataPolicy ?? ImgCs.MetadataPolicy.KeepAll;
        init
        {
            OptionGuard.Defined(value, nameof(MetadataPolicy));
            _metadataPolicy = value;
        }
    }
}
