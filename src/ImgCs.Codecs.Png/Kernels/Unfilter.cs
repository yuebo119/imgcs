// PNG 逆滤波（ISO/IEC 15948 滤波类型 0 至 4）。三档 SIMD 输出逐字节一致。
namespace ImgCs.Codecs.Png.Kernels;

internal static class Unfilter
{
    /// <summary>标量路径。前一行是本 pass 的上一行（首行为全 0）。按滤波类型分派一次，行内不再逐字节分支。</summary>
    public static void Scalar(byte filter, int bytesPerPixel, ReadOnlySpan<byte> current, ReadOnlySpan<byte> previous, Span<byte> output)
    {
        var rowLength = current.Length;
        switch (filter)
        {
            case 0:
                current.CopyTo(output);
                return;

            case 1:
            {
                for (var i = 0; i < bytesPerPixel && i < rowLength; i++) output[i] = current[i];
                for (var x = bytesPerPixel; x < rowLength; x++) output[x] = (byte)(current[x] + output[x - bytesPerPixel]);
                return;
            }

            case 2:
            {
                for (var x = 0; x < rowLength; x++) output[x] = (byte)(current[x] + previous[x]);
                return;
            }

            case 3:
            {
                for (var i = 0; i < bytesPerPixel && i < rowLength; i++) output[i] = (byte)(current[i] + (previous[i] >> 1));
                for (var x = bytesPerPixel; x < rowLength; x++)
                {
                    output[x] = (byte)(current[x] + ((output[x - bytesPerPixel] + previous[x]) >> 1));
                }

                return;
            }

            case 4:
            {
                for (var i = 0; i < bytesPerPixel && i < rowLength; i++) output[i] = (byte)(current[i] + Paeth(0, previous[i], 0));
                for (var x = bytesPerPixel; x < rowLength; x++)
                {
                    output[x] = (byte)(current[x] + Paeth(output[x - bytesPerPixel], previous[x], previous[x - bytesPerPixel]));
                }

                return;
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(filter), filter, "非法的滤波类型");
        }
    }

    public static void Vector256(byte filter, int bytesPerPixel, ReadOnlySpan<byte> current, ReadOnlySpan<byte> previous, Span<byte> output) =>
        Scalar(filter, bytesPerPixel, current, previous, output);

    public static void Vector128(byte filter, int bytesPerPixel, ReadOnlySpan<byte> current, ReadOnlySpan<byte> previous, Span<byte> output) =>
        Scalar(filter, bytesPerPixel, current, previous, output);

    private static byte Paeth(int a, int b, int c)
    {
        var p = a + b - c;
        var pa = Math.Abs(p - a);
        var pb = Math.Abs(p - b);
        var pc = Math.Abs(p - c);
        return (byte)(pa <= pb && pa <= pc ? a : pb <= pc ? b : c);
    }
}
