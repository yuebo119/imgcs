namespace ImgCs.Imaging;

/// <summary>
/// 只读像素视图：数据、尺寸、步长与布局。几何与逐像素滤镜入口统一收本类型，
/// 替代 <c>(span, width, height, stride)</c> 参数四元组（ADR-023）。
/// </summary>
/// <remarks>
/// 布局只承载约束，不改变内核的通道语义：几何内核按 4 字节通道独立搬运与重采样，
/// 因此接受 <see cref="PixelFormat.Rgba32"/> 与 <see cref="PixelFormat.Bgra32"/>，
/// 其它布局在入口返回 <see cref="ProcessingError.UnsupportedFeature"/>。
/// 逐像素滤镜按布局通道偏移取值，接受 5 种 8 位布局；16 位布局返回同一错误。
/// </remarks>
public readonly ref struct ImageView
{
    /// <summary>按 RGBA8 构造视图。</summary>
    public ImageView(ReadOnlySpan<byte> pixels, int width, int height, int stride)
        : this(pixels, width, height, stride, PixelFormat.Rgba32)
    {
    }

    /// <summary>按指定布局构造视图。</summary>
    public ImageView(ReadOnlySpan<byte> pixels, int width, int height, int stride, PixelFormat format)
    {
        Pixels = pixels;
        Width = width;
        Height = height;
        Stride = stride;
        Format = format;
    }

    /// <summary>像素数据，按行主序。</summary>
    public ReadOnlySpan<byte> Pixels { get; }

    /// <summary>像素宽度。</summary>
    public int Width { get; }

    /// <summary>像素高度。</summary>
    public int Height { get; }

    /// <summary>行跨度（字节），必须不小于 <c>Width × 每像素字节数</c>。</summary>
    public int Stride { get; }

    /// <summary>像素布局。</summary>
    public PixelFormat Format { get; }

    /// <summary>
    /// 解构为内部实现使用的四元组。internal：公开解构必须带 <see cref="Format"/>，
    /// 否则重建视图会静默退回 Rgba32 语义（ADR-027 形态收口 A-4）。
    /// </summary>
    internal void Deconstruct(out ReadOnlySpan<byte> pixels, out int width, out int height, out int stride)
    {
        pixels = Pixels;
        width = Width;
        height = Height;
        stride = Stride;
    }

    /// <summary>解构并带出布局：重建视图时不再静默退回 Rgba32 语义（ADR-027）。</summary>
    public void Deconstruct(out ReadOnlySpan<byte> pixels, out int width, out int height, out int stride, out PixelFormat format)
    {
        pixels = Pixels;
        width = Width;
        height = Height;
        stride = Stride;
        format = Format;
    }
}
