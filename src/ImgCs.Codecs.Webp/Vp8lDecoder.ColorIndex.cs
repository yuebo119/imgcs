// VP8L 颜色索引展开（调色板）与变换描述类型。
namespace ImgCs.Codecs.Webp;

internal static partial class Vp8lDecoder
{
    /// <summary>调色板展开：行宽从 packedWidth 变为 outputWidth，结果写入调用方提供的整帧缓冲。
    /// 返回 false 表示索引超出声明调色板（审计修复 2026-12-14：旧实现静默返回 0 色）。</summary>
    private static bool InverseColorIndexing(
        ReadOnlySpan<uint> pixels, int packedWidth, int height, Transform transform, Span<uint> output, int outputWidth)
    {
        var tableSize = transform.Data.Length;
        var widthBits = transform.Bits;

        if (packedWidth <= 0) return false;

        var table = new uint[Math.Max(1, tableSize)];
        var last = 0u;
        for (var i = 0; i < tableSize && i < transform.Data.Length; i++)
        {
            last = AddPixels(transform.Data[i], last) & 0xFFFFFFFF;
            table[i] = last;
        }

        var tableLength = table.Length;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < packedWidth; x++)
            {
                var packed = (int)((pixels[y * packedWidth + x] >> 8) & 0xFF);
                if (widthBits == 0)
                {
                    if (packed >= tableLength) return false;
                    output[y * outputWidth + x] = table[packed];
                    continue;
                }

                var bundle = 1 << widthBits;
                var mask = (1 << (8 >> widthBits)) - 1;
                for (var i = 0; i < bundle; i++)
                {
                    var targetX = x * bundle + i;
                    if (targetX >= outputWidth) continue;
                    var index = (packed >> (i * (8 >> widthBits))) & mask;
                    if (index >= tableLength) return false;
                    output[y * outputWidth + targetX] = table[index];
                }
            }
        }

        return true;
    }

    private enum TransformKind
    {
        Predictor,
        Color,
        SubtractGreen,
        ColorIndexing,
    }

    private sealed class Transform
    {
        public TransformKind Kind;
        public int Bits;
        public uint[] Data = [];

        public int WidthAtRead;

        public int PackedWidth;
    }
}
