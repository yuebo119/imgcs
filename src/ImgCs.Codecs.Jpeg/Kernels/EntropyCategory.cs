// 熵编码幅度类别（T.81 Annex F.1.2.1）：|value| 的二进制位数。
// 生产路径用 Loop 之外的实现前须经 --kernel jpeg-category 沙盒准入（≥1.3×）。
// kernel: jpeg.entropy.category
// falsified: none
using System.Numerics;

namespace ImgCs.Codecs.Jpeg.Kernels;

internal static class EntropyCategory
{
    /// <summary>逐位移位计数（JpegEncoder 现行实现）。</summary>
    public static int Loop(int value)
    {
        var magnitude = Math.Abs(value);
        var category = 0;
        while (magnitude > 0)
        {
            category++;
            magnitude >>= 1;
        }

        return category;
    }

    /// <summary>BitOperations.Log2 + 1：单条 LZCNT 指令。</summary>
    public static int Log2(int value) => value == 0 ? 0 : BitOperations.Log2((uint)Math.Abs(value)) + 1;
}
