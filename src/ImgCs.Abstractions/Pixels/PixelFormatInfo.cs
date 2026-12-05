namespace ImgCs.Primitives.Pixels;

/// <summary>
/// 像素布局的字节度量与通道偏移（ADR-017）。布局由公共枚举 <see cref="ImgCs.PixelFormat"/> 表达，
/// 本类型只做查表推导，供解码门面与图像处理层共用，避免两侧各写一份 switch。
/// </summary>
internal static class PixelFormatInfo
{
    /// <summary>每像素字节数。未定义的枚举值返回 0，调用方据此判失败（位深为返回值乘 8）。</summary>
    public static int BytesPerPixel(PixelFormat format) => format switch
    {
        PixelFormat.Rgba32 or PixelFormat.Bgra32 => 4,
        PixelFormat.Rgb24 or PixelFormat.Bgr24 => 3,
        PixelFormat.Gray8 => 1,
        PixelFormat.Rgba64 => 8,
        PixelFormat.Rgb48 => 6,
        PixelFormat.Gray16 => 2,
        _ => 0,
    };

    /// <summary>是否为 16 位布局（ADR-018）。16 位布局的通道元素宽度是 2 字节。</summary>
    public static bool Is16Bit(PixelFormat format) =>
        format is PixelFormat.Rgba64 or PixelFormat.Rgb48 or PixelFormat.Gray16;

    /// <summary>每通道位深：8 或 16；未定义的枚举值返回 0。</summary>
    public static int BitsPerChannel(PixelFormat format)
    {
        var bpp = BytesPerPixel(format);
        if (bpp == 0) return 0;
        return Is16Bit(format) ? 16 : 8;
    }

    /// <summary>
    /// 通道字节偏移。灰度布局三通道都指向 0（读取任意通道等价）；
    /// 无 alpha 存储位的布局（3 通道与灰度）返回 AlphaOffset = -1。
    /// </summary>
    public static Layout Describe(PixelFormat format) => format switch
    {
        PixelFormat.Rgba32 => new Layout(format, 4, 0, 1, 2, 3),
        PixelFormat.Bgra32 => new Layout(format, 4, 2, 1, 0, 3),
        PixelFormat.Rgb24 => new Layout(format, 3, 0, 1, 2, -1),
        PixelFormat.Bgr24 => new Layout(format, 3, 2, 1, 0, -1),
        PixelFormat.Gray8 => new Layout(format, 1, 0, 0, 0, -1),
        _ => new Layout(format, 0, -1, -1, -1, -1),
    };

    /// <summary>
    /// 循环外解析一次的布局视图：热路径只做乘法与偏移取值，不含分支。
    /// 成员刻意用字段而非属性：属性 getter 跨程序集不内联（Imaging 在另一程序集），
    /// 实测会让逐像素滤镜慢 15% 以上；字段访问在 IL 里是 ldfld，无调用开销。
    /// <see cref="IsValid"/> 等派生判断保留为属性（只在入口调用一次，不在热循环内）。
    /// </summary>
    internal readonly struct Layout
    {
        internal Layout(PixelFormat format, int bytesPerPixel, int redOffset, int greenOffset, int blueOffset, int alphaOffset)
        {
            Format = format;
            BytesPerPixel = bytesPerPixel;
            RedOffset = redOffset;
            GreenOffset = greenOffset;
            BlueOffset = blueOffset;
            AlphaOffset = alphaOffset;
        }

        internal readonly PixelFormat Format;

        internal readonly int BytesPerPixel;

        internal readonly int RedOffset;

        internal readonly int GreenOffset;

        internal readonly int BlueOffset;

        /// <summary>alpha 字节偏移；-1 表示该布局不存储 alpha。</summary>
        internal readonly int AlphaOffset;

        internal bool IsValid => BytesPerPixel > 0;

        internal bool HasAlpha => AlphaOffset >= 0;

        /// <summary>是否彩色布局（非单通道灰度）。灰度布局上色彩类滤镜无意义。</summary>
        internal bool IsColor => BytesPerPixel >= 3;
    }
}
