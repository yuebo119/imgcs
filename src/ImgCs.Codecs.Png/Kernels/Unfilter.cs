// PNG 逆滤波（ISO/IEC 15948 滤波类型 0 至 4）。三档 SIMD 输出逐字节一致。
namespace ImgCs.Codecs.Png.Kernels;

internal static class Unfilter
{
    /// <summary>标量路径。前一行是本 pass 的上一行（首行为全 0）。</summary>
    public static void Scalar(byte filter, int bytesPerPixel, ReadOnlySpan<byte> current, ReadOnlySpan<byte> previous, Span<byte> output)
    {
        var rowLength = current.Length;
        for (var x = 0; x < rowLength; x++)
        {
            var a = x >= bytesPerPixel ? output[x - bytesPerPixel] : 0;
            var b = previous[x];
            var c = x >= bytesPerPixel ? previous[x - bytesPerPixel] : 0;
            output[x] = (byte)(current[x] + UnfilterValue(filter, a, b, c));
        }
    }

    public static void Vector256(byte filter, int bytesPerPixel, ReadOnlySpan<byte> current, ReadOnlySpan<byte> previous, Span<byte> output)
    {
        // 逐元素推进（左邻来自本行已还原的输出）；向量化改造以整行视角进行，见 T-M2-04 阶段 2 记录。
        var rowLength = current.Length;
        for (var i = 0; i < rowLength; i++)
        {
            var a = i >= bytesPerPixel ? output[i - bytesPerPixel] : 0;
            var b = previous[i];
            var c = i >= bytesPerPixel ? previous[i - bytesPerPixel] : 0;
            output[i] = (byte)(current[i] + UnfilterValue(filter, a, b, c));
        }
    }

    public static void Vector128(byte filter, int bytesPerPixel, ReadOnlySpan<byte> current, ReadOnlySpan<byte> previous, Span<byte> output)
    {
        Scalar(filter, bytesPerPixel, current, previous, output);
    }

    private static byte UnfilterValue(byte filter, int a, int b, int c) => filter switch
    {
        0 => 0,
        1 => (byte)a,
        2 => (byte)b,
        3 => (byte)((a + b) >> 1),
        4 => (byte)Paeth(a, b, c),
        _ => throw new ArgumentOutOfRangeException(nameof(filter), filter, "非法的滤波类型"),
    };

    private static byte Paeth(int a, int b, int c)
    {
        var p = a + b - c;
        var pa = Math.Abs(p - a);
        var pb = Math.Abs(p - b);
        var pc = Math.Abs(p - c);
        return (byte)(pa <= pb && pa <= pc ? a : pb <= pc ? b : c);
    }
}
