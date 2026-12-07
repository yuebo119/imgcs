// CMYK / YCCK 色彩转换（ADR-033）：4 分量 JPEG → RGBA8，全部整数实现（ADR-005）。
// kernel: jpeg.cmyk
// falsified: none
namespace ImgCs.Codecs.Jpeg.Kernels;

internal static partial class ColorConvert
{
    /// <summary>
    /// CMYK → RGBA8。文件按 Adobe 反转约定存储（存储值 = 255 - 油墨量），
    /// 转 sRGB 用乘性减法混色：R = storedC × storedK / 255（ADR-033 §2）。
    /// </summary>
    public static void CmykToRgba(
        ReadOnlySpan<byte> c,
        ReadOnlySpan<byte> m,
        ReadOnlySpan<byte> y,
        ReadOnlySpan<byte> k,
        Span<byte> destination,
        int pixelCount)
    {
        for (var i = 0; i < pixelCount; i++)
        {
            var offset = i * 4;
            var black = k[i];
            destination[offset] = Multiply(c[i], black);
            destination[offset + 1] = Multiply(m[i], black);
            destination[offset + 2] = Multiply(y[i], black);
            destination[offset + 3] = 255;
        }
    }

    /// <summary>
    /// YCCK → RGBA8：Y/Cb/Cr 按 BT.601 全范围解码后得到 C/M/Y 油墨量，
    /// 再与反转存储的 K 做乘性混色：R = (255 - C) × storedK / 255（ADR-033 §2）。
    /// </summary>
    public static void YcckToRgba(
        ReadOnlySpan<byte> y,
        ReadOnlySpan<byte> cb,
        ReadOnlySpan<byte> cr,
        ReadOnlySpan<byte> k,
        Span<byte> destination,
        int pixelCount)
    {
        YCbCrToRgba(y, cb, cr, destination, pixelCount);
        for (var i = 0; i < pixelCount; i++)
        {
            var offset = i * 4;
            var black = k[i];
            destination[offset] = Multiply((byte)(255 - destination[offset]), black);
            destination[offset + 1] = Multiply((byte)(255 - destination[offset + 1]), black);
            destination[offset + 2] = Multiply((byte)(255 - destination[offset + 2]), black);
        }
    }

    /// <summary>a × b / 255，四舍五入。</summary>
    private static byte Multiply(byte a, byte b) => (byte)((a * b + 127) / 255);
}
