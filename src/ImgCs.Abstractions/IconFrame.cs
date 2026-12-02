namespace ImgCs;

/// <summary>
/// ICO/CUR 多尺寸编码的单帧输入。像素为 RGBA8、行主序，stride 以字节计。
/// 多尺寸时由调用方为每个目标尺寸准备一帧（可用 ImgCs.Imaging.ImageOps.Resize）。
/// </summary>
public readonly struct IconFrame
{
    /// <summary>构造单帧；热点只对 CUR 生效，默认左上角。</summary>
    public IconFrame(
        ReadOnlyMemory<byte> pixels,
        int width,
        int height,
        int stride,
        int hotspotX = 0,
        int hotspotY = 0)
    {
        Pixels = pixels;
        Width = width;
        Height = height;
        Stride = stride;
        HotspotX = hotspotX;
        HotspotY = hotspotY;
    }

    /// <summary>RGBA8 像素。</summary>
    public ReadOnlyMemory<byte> Pixels { get; }

    /// <summary>像素宽度，1 至 256。</summary>
    public int Width { get; }

    /// <summary>像素高度，1 至 256。</summary>
    public int Height { get; }

    /// <summary>行跨度（字节），必须不小于 <c>Width * 4</c>。</summary>
    public int Stride { get; }

    /// <summary>CUR 热点 X 坐标；ICO 忽略。</summary>
    public int HotspotX { get; }

    /// <summary>CUR 热点 Y 坐标；ICO 忽略。</summary>
    public int HotspotY { get; }
}
