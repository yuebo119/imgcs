namespace ImgCs;

/// <summary>JPEG 编码选项（基线；标准 Huffman 表，可选按内容优化）。</summary>
public readonly struct JpegEncodeOptions
{
    private readonly int? _quality;

    /// <summary>默认选项（等价于 <c>default</c>）：质量 85、4:2:0 采样。</summary>
    public static JpegEncodeOptions Default => default;

    /// <summary>有损格式的质量，1 至 100，默认 85。超出范围在 init 抛 <see cref="ArgumentOutOfRangeException"/>。</summary>
    public int Quality
    {
        get => _quality ?? 85;
        init
        {
            if (value is < 1 or > 100)
                throw new ArgumentOutOfRangeException(nameof(value), "Quality 范围 1 至 100");
            _quality = value;
        }
    }

    private readonly JpegSampling? _sampling;

    /// <summary>色度采样形态，默认 4:2:0；未定义的枚举值在 init 抛 <see cref="ArgumentOutOfRangeException"/>。</summary>
    public JpegSampling Sampling
    {
        get => _sampling ?? JpegSampling.Ycbcr420;
        init
        {
            OptionGuard.Defined(value, nameof(Sampling));
            _sampling = value;
        }
    }

    /// <summary>
    /// 要写回的元数据（ADR-035，对应 IR-02）。默认 <see cref="ImageMetadata.Empty"/>：
    /// 不写任何元数据块，产物与不带本选项时逐字节一致。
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

    /// <summary>
    /// 是否按内容优化 Huffman 表（ADR-035，对应 IR-13）：第一遍统计符号频次、第二遍写最优表。
    /// 默认 false，产物与标准表逐字节一致；开启时体积目标降 2% 至 5%。
    /// </summary>
    public bool OptimizeHuffmanTables { get; init; }
}

/// <summary>
/// JPEG 色度采样形态。取值是「输出形态」而非单维采样率：<see cref="Grayscale"/> 只编码亮度通道，
/// 与三个 YCbCr 采样档同列；选中它时其它采样档不参与。
/// </summary>
public enum JpegSampling : byte
{
    /// <summary>4:2:0：两方向各减半。</summary>
    Ycbcr420 = 0,

    /// <summary>4:2:2：仅水平减半。</summary>
    Ycbcr422 = 1,

    /// <summary>4:4:4：不降采样。</summary>
    Ycbcr444 = 2,

    /// <summary>灰度，只编码亮度通道。</summary>
    Grayscale = 3,
}
