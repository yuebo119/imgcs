// CRC32（PNG 规范定义，IEEE 802.3 反射多项式 0xEDB88320）。
// 切片 by-16：16 张 256 项表（16 KB，L1 常驻），每轮消费 16 字节，串行依赖链每轮只推进一次；
// 逐字节版的依赖链是每字节一次，二者在 8 MB 量级上差十余倍。
using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace ImgCs.Core;

internal static class Crc32
{
    private static readonly uint[][] Tables = BuildTables();

    private static uint[][] BuildTables()
    {
        var tables = new uint[16][];
        tables[0] = new uint[256];
        for (var n = 0; n < 256; n++)
        {
            var c = (uint)n;
            for (var k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            }

            tables[0][n] = c;
        }

        // 后续每张表都是上一张的「再消费一个字节」：T[i][n] = T[i-1][n] 右移一字节后并入基表
        for (var i = 1; i < tables.Length; i++)
        {
            var previous = tables[i - 1];
            var current = new uint[256];
            for (var n = 0; n < 256; n++)
            {
                var c = previous[n];
                current[n] = (c >> 8) ^ tables[0][c & 0xFF];
            }

            tables[i] = current;
        }

        return tables;
    }

    public static uint Compute(ReadOnlySpan<byte> data) => ~Update(0xFFFFFFFFu, data);

    /// <summary>
    /// 增量更新：<paramref name="crc"/> 为未取反的累加值（首次传 0xFFFFFFFF），
    /// 返回新的累加值；最终结果仍需按位取反。供分段数据（如 PNG 的多个 IDAT 块）一次读取内累计。
    /// </summary>
    public static uint Update(uint crc, ReadOnlySpan<byte> data)
    {
        var length = data.Length;
        var index = 0;

        for (; index + 16 <= length; index += 16)
        {
            // 最早消费的字并入当前 CRC；后续三个字独立查表后再一起归并
            var w0 = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(index, 4)) ^ crc;
            var w1 = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(index + 4, 4));
            var w2 = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(index + 8, 4));
            var w3 = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(index + 12, 4));
            crc = Tables[15][w0 & 0xFF] ^ Tables[14][(w0 >> 8) & 0xFF] ^ Tables[13][(w0 >> 16) & 0xFF] ^ Tables[12][w0 >> 24]
                ^ Tables[11][w1 & 0xFF] ^ Tables[10][(w1 >> 8) & 0xFF] ^ Tables[9][(w1 >> 16) & 0xFF] ^ Tables[8][w1 >> 24]
                ^ Tables[7][w2 & 0xFF] ^ Tables[6][(w2 >> 8) & 0xFF] ^ Tables[5][(w2 >> 16) & 0xFF] ^ Tables[4][w2 >> 24]
                ^ Tables[3][w3 & 0xFF] ^ Tables[2][(w3 >> 8) & 0xFF] ^ Tables[1][(w3 >> 16) & 0xFF] ^ Tables[0][w3 >> 24];
        }

        for (; index < length; index++) crc = Tables[0][(byte)(crc ^ data[index])] ^ (crc >> 8);

        return crc;
    }

    /// <summary>
    /// 逐字节参考实现（沙盒对照与测试判据用）：语义即 CRC32 定义，不参与生产路径。
    /// </summary>
    public static uint ComputeBytewise(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var value in data) crc = Tables[0][(byte)(crc ^ value)] ^ (crc >> 8);
        return ~crc;
    }

    /// <summary>分片累加（IDAT 拼接后再整体校验时无需中间状态）。</summary>
    public static uint Compute(ReadOnlySpan<byte> first, ReadOnlySpan<byte> second) => Compute([.. first, .. second]);
}
