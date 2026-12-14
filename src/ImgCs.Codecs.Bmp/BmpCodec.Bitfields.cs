// BMP 位域通道值提取（file-size 门禁拆分）。
namespace ImgCs.Codecs.Bmp;

internal static partial class BmpCodec
{
    /// <summary>按掩码取通道值并缩放到 0..255。</summary>
    private static byte Extract(uint value, uint mask)
    {
        if (mask == 0) return 0;
        var shift = System.Numerics.BitOperations.TrailingZeroCount(mask);
        var bits = System.Numerics.BitOperations.PopCount(mask);
        var raw = (value & mask) >> shift;
        if (bits == 8) return (byte)raw;

        // 审计修复（2026-12-14）：非 5/6/8 位通道曾按右移截断，1 到 4 位与 9 到 15 位
        // 通道的值域被截顶。统一按掩码值域线性缩放，任意位宽口径一致。
        var max = bits >= 32 ? uint.MaxValue : (1u << bits) - 1;
        var scaled = ((ulong)raw * 255 + max / 2) / max;
        return (byte)scaled;
    }
}
