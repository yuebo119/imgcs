namespace ImgCs.Core.Capabilities;

/// <summary>
/// 解码能力位（ADR-022 决策 1）。能力矩阵的单一事实源是本表，
/// 门面分派、文档矩阵与能力测试都从它派生，不允许在别处再现同类判断。
/// </summary>
[Flags]
internal enum DecodeCapability : ushort
{
    None = 0,

    /// <summary>读头信息（TryReadInfo）。</summary>
    Info = 1 << 0,

    /// <summary>整图解码为 8 位像素（含各 8/16 位输出布局的兼容升位路径）。</summary>
    Rgba8 = 1 << 1,

    /// <summary>行窗口快路径：区域解码可跳过窗口外的展开与写出，而不是整图解码后裁剪。</summary>
    Window = 1 << 2,

    /// <summary>
    /// 直接产出 16 位像素，不经 8 位中转。保留位定义，本轮无格式声明：
    /// 16 位源请求 16 位布局时返回 UnsupportedFeature（ADR-022 决策 3）。
    /// </summary>
    Depth16 = 1 << 3,

    /// <summary>浮点输出域（TryDecodeFloat / TryDecodeFloatInto）。</summary>
    Float32 = 1 << 4,

    /// <summary>帧枚举（TryEnumerateFrames）。</summary>
    Frames = 1 << 5,

    /// <summary>多页读取（页计数与按页解码）。</summary>
    Pages = 1 << 6,

    /// <summary>元数据块提取（TryReadMetadata）。</summary>
    Metadata = 1 << 7,

    /// <summary>
    /// <see cref="DecodeOptions.ApplyOrientation"/> 对该格式产生效果。
    /// 门面消费此位（B-3）：未声明的格式忽略该开关，不走整图中转。
    /// </summary>
    Orientation = 1 << 8,

    /// <summary>
    /// <see cref="DecodeOptions.ScaleDenom"/> 对该格式产生效果。
    /// 文档位：行为由各 codec 自读选项，门面不查此位；声明必须与 codec 实现一致（能力测试校验）。
    /// </summary>
    Scale = 1 << 9,
}

/// <summary>编码能力位（ADR-022 决策 1）。</summary>
[Flags]
internal enum EncodeCapability : ushort
{
    None = 0,

    /// <summary>从 RGBA8 编码。</summary>
    Rgba8 = 1 << 0,

    /// <summary>从 RGBA float 编码（TryEncodeFloat，目标格式由选项类型判别）。</summary>
    Float32 = 1 << 1,

    /// <summary>帧序列编码（IconFrame 多尺寸图标 / AnimationFrame 动画帧）。</summary>
    Frames = 1 << 2,

    /// <summary>平铺编码。</summary>
    Tiles = 1 << 3,

    /// <summary>有损编码（存在质量参数）。当前仅 WebP 声明（ADR-026，2026-12-06 公开）。</summary>
    Lossy = 1 << 4,

    /// <summary>编码时接受元数据并写入容器（ADR-035，IR-02）。</summary>
    Metadata = 1 << 5,
}

/// <summary>能力表条目。选项效果域（Orientation / Scale）由解码位集表达。</summary>
internal readonly struct CodecEntry
{
    public readonly ImageFormat Format;
    public readonly DecodeCapability Decode;
    public readonly EncodeCapability Encode;

    public CodecEntry(ImageFormat format, DecodeCapability decode, EncodeCapability encode)
    {
        Format = format;
        Decode = decode;
        Encode = encode;
    }
}

/// <summary>
/// 格式能力表（ADR-022 决策 1）。索引即 <see cref="ImageFormat"/> 的整数值，
/// 查表为数组索引，无分支。
/// </summary>
internal static class CodecCapabilityTable
{
    private const DecodeCapability All8 = DecodeCapability.Info | DecodeCapability.Rgba8;

    /// <summary>
    /// 13 种格式一行，按 <see cref="ImageFormat"/> 枚举顺序；索引 0 是 Unknown 占位。
    /// 声明与实现不一致由 <c>tools/capability-matrix.mjs --check</c> 与能力测试共同拦截。
    /// </summary>
    private static readonly CodecEntry[] Table =
    [
        new(ImageFormat.Unknown, DecodeCapability.None, EncodeCapability.None),

        // JPEG：方向与 DCT 缩放是唯一对该格式生效的形态选项；元数据写回（ADR-035）。
        new(ImageFormat.Jpeg, All8 | DecodeCapability.Metadata | DecodeCapability.Orientation | DecodeCapability.Scale, EncodeCapability.Rgba8 | EncodeCapability.Metadata),

        // PNG：唯一有行窗口快路径的格式；APNG 帧枚举与帧编码（ADR-031）；方向（eXIf，ADR-035）；元数据写回。
        new(ImageFormat.Png, All8 | DecodeCapability.Window | DecodeCapability.Frames | DecodeCapability.Metadata | DecodeCapability.Orientation, EncodeCapability.Rgba8 | EncodeCapability.Frames | EncodeCapability.Metadata),

        new(ImageFormat.Gif, All8 | DecodeCapability.Frames, EncodeCapability.Rgba8 | EncodeCapability.Frames),
        new(ImageFormat.Bmp, All8, EncodeCapability.Rgba8),

        // TIFF：多页、浮点专用入口、平铺编码；方向（IFD0 tag 274，ADR-036）。
        new(ImageFormat.Tiff, All8 | DecodeCapability.Pages | DecodeCapability.Float32 | DecodeCapability.Metadata | DecodeCapability.Orientation, EncodeCapability.Rgba8 | EncodeCapability.Float32 | EncodeCapability.Tiles),

        // WebP：动画帧枚举与帧编码（ADR-031）；有损编码按 ADR-026（2026-12-06 裁决）公开，声明 Lossy 能力；方向（EXIF，ADR-035）；元数据写回。
        new(ImageFormat.Webp, All8 | DecodeCapability.Frames | DecodeCapability.Metadata | DecodeCapability.Orientation, EncodeCapability.Rgba8 | EncodeCapability.Lossy | EncodeCapability.Frames | EncodeCapability.Metadata),

        new(ImageFormat.Qoi, All8, EncodeCapability.Rgba8),
        new(ImageFormat.Tga, All8, EncodeCapability.Rgba8),

        // PBM：P5/P6 的 16 位是每通道 16 位。
        new(ImageFormat.Pbm, All8, EncodeCapability.Rgba8),

        // ICO/CUR：多尺寸编码；ANI 只解不编。
        new(ImageFormat.Ico, All8, EncodeCapability.Rgba8 | EncodeCapability.Frames),
        new(ImageFormat.Cur, All8, EncodeCapability.Rgba8 | EncodeCapability.Frames),
        new(ImageFormat.Ani, All8, EncodeCapability.None),

        // EXR：只有浮点入口；通用 RGBA8 路径不支持。
        new(ImageFormat.Exr, DecodeCapability.Info | DecodeCapability.Float32, EncodeCapability.Float32),
    ];

    /// <summary>索引取条目；越界或格式错位返回 false。</summary>
    private static bool TryGet(ImageFormat format, out CodecEntry entry)
    {
        var index = (int)format;
        if ((uint)index >= (uint)Table.Length || Table[index].Format != format)
        {
            entry = default;
            return false;
        }

        entry = Table[index];
        return true;
    }

    /// <summary>该格式是否声明了指定解码能力（全部位同时成立）。</summary>
    public static bool SupportsDecode(ImageFormat format, DecodeCapability capability) =>
        TryGet(format, out var entry) && (entry.Decode & capability) == capability;

    /// <summary>该格式是否声明了指定编码能力（全部位同时成立）。</summary>
    public static bool SupportsEncode(ImageFormat format, EncodeCapability capability) =>
        TryGet(format, out var entry) && (entry.Encode & capability) == capability;

    /// <summary>全部条目，供工具生成文档矩阵与测试枚举。</summary>
    public static ReadOnlySpan<CodecEntry> Entries => Table;
}
