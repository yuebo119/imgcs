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
        _ => 0,
    };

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
    /// <see cref="IsValid"/> 为 false 表示枚举值未定义。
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

        internal PixelFormat Format { get; }

        internal int BytesPerPixel { get; }

        internal int RedOffset { get; }

        internal int GreenOffset { get; }

        internal int BlueOffset { get; }

        /// <summary>alpha 字节偏移；-1 表示该布局不存储 alpha。</summary>
        internal int AlphaOffset { get; }

        internal bool IsValid => BytesPerPixel > 0;

        internal bool HasAlpha => AlphaOffset >= 0;

        /// <summary>是否彩色布局（非单通道灰度）。灰度布局上色彩类滤镜无意义。</summary>
        internal bool IsColor => BytesPerPixel >= 3;
    }
}
