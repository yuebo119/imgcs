namespace ImgCs;

/// <summary>
/// WebP 有损编码选项。产品能力按 ADR-026 于 2026-12-06 公开：
/// 体积与 PSNR 判据未达标，质量/体积低于参考实现，调用方按需选型。
/// </summary>
public readonly struct WebpLossyEncodeOptions
{
    private readonly int? _quality;

    /// <summary>默认选项（等价于 <c>default</c>）：质量 75。</summary>
    public static WebpLossyEncodeOptions Default => default;

    /// <summary>质量 0 至 100，默认 75。超出范围在 init 抛 <see cref="ArgumentOutOfRangeException"/>。</summary>
    public int Quality
    {
        get => _quality ?? 75;
        init
        {
            if (value is < 0 or > 100)
                throw new ArgumentOutOfRangeException(nameof(value), "Quality 范围 0 至 100");
            _quality = value;
        }
    }

    /// <summary>
    /// 要写回的元数据（ADR-035，对应 IR-02）。默认 <see cref="ImageMetadata.Empty"/>：
    /// 不写任何元数据块，有元数据时容器升级为 VP8X，空元数据产物与现状逐字节一致。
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
