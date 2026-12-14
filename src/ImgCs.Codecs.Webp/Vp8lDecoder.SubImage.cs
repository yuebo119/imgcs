// VP8L 子图解码与取整辅助（file-size 门禁拆分）。
namespace ImgCs.Codecs.Webp;

internal static partial class Vp8lDecoder
{
    private static int DivRoundUp(int value, int divisor) => (value + divisor - 1) / divisor;

    /// <summary>
    /// 解码一幅 VP8L 子图（变换数据、meta 熵图）：结果需要长期保留，故按尺寸新建数组。
    /// 主图不走这里，主图写进池化缓冲（<see cref="TryDecodeInto"/>）。
    /// </summary>
    private static uint[] DecodeSubImage(ref Vp8lBitReader reader, int width, int height)
    {
        if (width <= 0 || height <= 0) return [];
        var pixels = new uint[width * height];
        return DecodeImage(ref reader, width, height, allowMeta: false, pixels) ? pixels : [];
    }
}
