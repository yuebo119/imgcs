// VP8L 前缀值读取（file-size 门禁拆分）：长度与距离码的基准值展开。
namespace ImgCs.Codecs.Webp;

internal static partial class Vp8lDecoder
{
    private static int ReadPrefixValue(ref Vp8lBitReader reader, int prefixCode)
    {
        if (prefixCode < 4) return prefixCode + 1;
        var extraBits = (prefixCode - 2) >> 1;
        var offset = (2 + (prefixCode & 1)) << extraBits;
        return offset + reader.ReadBits(extraBits) + 1;
    }
}
