// CRC32（PNG 规范定义，IEEE 802.3 反射多项式 0xEDB88320）。
// 硬件路径使用 PCLMULQDQ 折叠；x86/ARM 的 CRC32 内置指令计算的是 CRC32C，
// 多项式不同，不能替代本路径。
// 两条路径：
// ① PCLMULQDQ 折叠（x86，长数据）：把 16 字节块折进 128 位累加器，不查表。
//    反射表示与折叠的多项式形式差一次位序变换，实现为「每字节位反转 → 非反射折叠 → 结果位反转」，
//    等价性由 --kernel crc-fold 与 ComputeBytewise 逐值对拍锁定（见 docs 与 perf-ledger）。
// ② 切片 by-16 表法（回退，及短数据）：16 张 256 项表（16 KB，L1 常驻），每轮消费 16 字节。
using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using ImgCs.Core.Simd;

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
        if (FoldEnabled && data.Length >= FoldThreshold && SimdCaps.Pclmulqdq && SimdCaps.Ssse3)
        {
            return UpdateFold(crc, data);
        }

        return UpdateTable(crc, data);
    }

    /// <summary>表法增量更新（回退路径，短数据与不支持 PCLMULQDQ 的平台）。</summary>
    public static uint UpdateTable(uint crc, ReadOnlySpan<byte> data)
    {
        var tables = Tables;
        var length = data.Length;
        var index = 0;

        // 未对齐直读：每轮 4 次 `data.Slice(index, 4)` 的边界检查是本段的主要开销
        // （沙盒 A/B：Slice 4.21 ms → Unsafe 2.97 ms，1.41×；扁平表只多贡献 0.02）。
        ref var head = ref MemoryMarshal.GetReference(data);
        for (; index + 16 <= length; index += 16)
        {
            // 最早消费的字并入当前 CRC；后续三个字独立查表后再一起归并
            var w0 = ReadUInt32(ref head, index) ^ crc;
            var w1 = ReadUInt32(ref head, index + 4);
            var w2 = ReadUInt32(ref head, index + 8);
            var w3 = ReadUInt32(ref head, index + 12);
            crc = tables[15][w0 & 0xFF] ^ tables[14][(w0 >> 8) & 0xFF] ^ tables[13][(w0 >> 16) & 0xFF] ^ tables[12][w0 >> 24]
                ^ tables[11][w1 & 0xFF] ^ tables[10][(w1 >> 8) & 0xFF] ^ tables[9][(w1 >> 16) & 0xFF] ^ tables[8][w1 >> 24]
                ^ tables[7][w2 & 0xFF] ^ tables[6][(w2 >> 8) & 0xFF] ^ tables[5][(w2 >> 16) & 0xFF] ^ tables[4][w2 >> 24]
                ^ tables[3][w3 & 0xFF] ^ tables[2][(w3 >> 8) & 0xFF] ^ tables[1][(w3 >> 16) & 0xFF] ^ tables[0][w3 >> 24];
        }

        for (; index < length; index++) crc = tables[0][(byte)(crc ^ data[index])] ^ (crc >> 8);

        return crc;
    }

    /// <summary>折叠路径开关（两态对拍用；生产恒为 true）。</summary>
    internal static bool FoldEnabled = true;

    /// <summary>低于此长度时表法更快：折叠有位反转与尾部归约的固定开销。</summary>
    private const int FoldThreshold = 64;

    /// <summary>x^128 mod P 与 x^192 mod P（自然位序，GF(2) 上由 x 反复乘 x 取模求得）。</summary>
    private const uint FoldK128 = 0xE8A45605;

    private const uint FoldK192 = 0xC5B9CD4C;

    private static readonly uint[] NaturalTable = BuildNaturalTable();

    private static uint[] BuildNaturalTable()
    {
        var table = new uint[256];
        for (var n = 0; n < 256; n++)
        {
            var c = (uint)n << 24;
            for (var k = 0; k < 8; k++) c = (c & 0x80000000u) != 0 ? (c << 1) ^ 0x04C11DB7u : c << 1;
            table[n] = c;
        }

        return table;
    }

    /// <summary>nibble → 反转后的高 4 位（结果仍在字节的高半）。</summary>
    private static readonly Vector128<byte> ReverseHighNibble = Vector128.Create<byte>(
        (ReadOnlySpan<byte>)[0x00, 0x80, 0x40, 0xC0, 0x20, 0xA0, 0x60, 0xE0, 0x10, 0x90, 0x50, 0xD0, 0x30, 0xB0, 0x70, 0xF0]);

    /// <summary>nibble → 反转后的低 4 位。</summary>
    private static readonly Vector128<byte> ReverseLowNibble = Vector128.Create<byte>(
        (ReadOnlySpan<byte>)[0x00, 0x08, 0x04, 0x0C, 0x02, 0x0A, 0x06, 0x0E, 0x01, 0x09, 0x05, 0x0D, 0x03, 0x0B, 0x07, 0x0F]);

    private static readonly Vector128<byte> LowNibbleMask = Vector128.Create((byte)0x0F);

    /// <summary>16 字节整块字节序反转，配合小端加载把 16 字节当大端整数。</summary>
    private static readonly Vector128<byte> ByteReverse = Vector128.Create<byte>(
        (ReadOnlySpan<byte>)[15, 14, 13, 12, 11, 10, 9, 8, 7, 6, 5, 4, 3, 2, 1, 0]);

    /// <summary>
    /// 逐字节位反转（nibble 查表两次）。低半字节反转后进高 4 位，高半字节反转后进低 4 位：
    /// bitrev8(b) = bitrev4(b & 0x0F) &lt;&lt; 4 | bitrev4(b &gt;&gt; 4)。
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Vector128<byte> ReverseBitsInBytes(Vector128<byte> value)
    {
        var lowToHigh = Ssse3.Shuffle(
            ReverseHighNibble, Vector128.BitwiseAnd(value, LowNibbleMask));
        var highToLow = Ssse3.Shuffle(
            ReverseLowNibble,
            Vector128.BitwiseAnd(Sse2.ShiftRightLogical(value.AsUInt16(), 4).AsByte(), LowNibbleMask));
        return Vector128.BitwiseOr(lowToHigh, highToLow);
    }

    /// <summary>读 16 字节块：逐字节位反转后按大端解释为 128 位（元素 1 = 高 64 位）。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<ulong> ReadBlockAsNatural(ref byte source, int offset)
    {
        var raw = Unsafe.ReadUnaligned<Vector128<byte>>(ref Unsafe.Add(ref source, offset));
        return Ssse3.Shuffle(ReverseBitsInBytes(raw), ByteReverse).AsUInt64();
    }

    /// <summary>
    /// PCLMULQDQ 折叠：每 16 字节块并入 128 位累加器。
    /// 非反射域形态为 acc ← acc·x^128 + block，实现为 clmul(acc_lo, x^128) ^ clmul(acc_hi, x^192)；
    /// 反射流先逐字节位反转进入非反射域，出口再位反转回反射域。
    /// </summary>
    private static uint UpdateFold(uint crc, ReadOnlySpan<byte> data)
    {
        var k128 = Vector128.Create((ulong)FoldK128);
        var k192 = Vector128.Create((ulong)FoldK192);
        ref var head = ref MemoryMarshal.GetReference(data);
        var length = data.Length;
        var full = length & ~15;

        // crc(init=I, M) = crc(0, M ^ I·x^(8n-32))，I 落在首块的最高 32 位（元素 1 的 bit 32..63）
        var init = Vector128.Create(0UL, (ulong)ReverseBits(crc) << 32);
        var accumulator = ReadBlockAsNatural(ref head, 0) ^ init;

        for (var offset = 16; offset < full; offset += 16)
        {
            accumulator = Pclmulqdq.CarrylessMultiply(accumulator, k128, 0x00)
                ^ Pclmulqdq.CarrylessMultiply(accumulator, k192, 0x01)
                ^ ReadBlockAsNatural(ref head, offset);
        }

        var crc32 = ReduceToCrc(new UInt128(accumulator.GetElement(1), accumulator.GetElement(0)));

        // 尾部续接：非反射状态机是流式的，等价于在 acc 之后继续消费位反转后的 tail 字节
        // （直接把 tail 并进 128 位累加器会因 UInt128 左移截断而丢高位）
        var table = NaturalTable;
        for (var i = full; i < length; i++)
        {
            crc32 = (crc32 << 8) ^ table[(byte)((crc32 >> 24) ^ ReverseByte(Unsafe.Add(ref head, (nint)i)))];
        }

        return ReverseBits(crc32);
    }

    /// <summary>(value · x^32) mod P：128 位值按大端逐字节过非反射表（表法本身已含 x^32 因子）。</summary>
    private static uint ReduceToCrc(UInt128 value)
    {
        var table = NaturalTable;
        var crc = 0u;
        var high = (ulong)(value >> 64);
        var low = (ulong)value;
        for (var shift = 56; shift >= 0; shift -= 8) crc = (crc << 8) ^ table[(byte)((crc >> 24) ^ (high >> shift))];
        for (var shift = 56; shift >= 0; shift -= 8) crc = (crc << 8) ^ table[(byte)((crc >> 24) ^ (low >> shift))];
        return crc;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte ReverseByte(byte value) => (byte)(ReverseBits(value) >> 24);

    internal static uint ReverseBits(uint value)
    {
        value = ((value >> 1) & 0x55555555u) | ((value & 0x55555555u) << 1);
        value = ((value >> 2) & 0x33333333u) | ((value & 0x33333333u) << 2);
        value = ((value >> 4) & 0x0F0F0F0Fu) | ((value & 0x0F0F0F0Fu) << 4);
        value = ((value >> 8) & 0x00FF00FFu) | ((value & 0x00FF00FFu) << 8);
        return (value >> 16) | (value << 16);
    }

    /// <summary>小端读 32 位；大端平台走字节序转换（<c>IsLittleEndian</c> 是 JIT 常量，分支被消除）。</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static uint ReadUInt32(ref byte head, int offset)
    {
        var raw = System.Runtime.CompilerServices.Unsafe.ReadUnaligned<uint>(
            ref System.Runtime.CompilerServices.Unsafe.Add(ref head, offset));
        return BitConverter.IsLittleEndian ? raw : BinaryPrimitives.ReverseEndianness(raw);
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
