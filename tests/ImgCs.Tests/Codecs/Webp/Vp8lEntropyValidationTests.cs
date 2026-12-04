using ImgCs.Codecs.Webp;
using Xunit;

namespace ImgCs.Tests;

/// <summary>
/// VP8L 熵段码表完整性（P0-F01）与 meta 组数上限（P0-F02）。
/// 用例用测试侧最小位流构造器（LSB 序，只写头部、无变换、单组/meta 组表），
/// 断言解码器在分配或产出像素之前拒绝畸形流。合法反例同时锁定构造器自身有效。
/// </summary>
[Trait("Category", "Webp")]
public class Vp8lEntropyValidationTests
{
    [Fact]
    public void TryDecode_NonFirstTableInvalid_ReturnsInvalidData()
    {
        // 红通道表是「全零码长」的 normal 码：码长码树为空，表非法。
        // 修复前：ReadGroup 继续返回该组、调用方只看首表，缺失通道按符号 0 解，流被静默接受。
        var bitstream = Build2x2(validRed: false);
        var destination = new byte[2 * 2 * 4];

        var ok = Vp8lDecoder.TryDecodeInto(bitstream, destination, 8, out _, out _);

        Assert.False(ok);
        Assert.Equal(Vp8lDecoder.Vp8lDecodeError.InvalidData, Vp8lDecoder.Error);
    }

    [Fact]
    public void TryDecode_FiveTablesValid_DecodesPixels()
    {
        // 合法反例：五张表都是单符号表，证明构造器与解码路径本身可用。
        var bitstream = Build2x2(validRed: true);
        var destination = new byte[2 * 2 * 4];

        var ok = Vp8lDecoder.TryDecodeInto(bitstream, destination, 8, out var width, out var height);

        Assert.True(ok);
        Assert.Equal(2, width);
        Assert.Equal(2, height);
        // 绿 0 表示 literal，红/蓝/透明度均为单符号 0 → RGBA 全 0，写出为 BGRA 全 0。
        Assert.All(destination, b => Assert.Equal(0, b));
    }

    [Fact]
    public void TryDecode_MetaGroupCountOverLimit_FailsBeforeGroupAllocation()
    {
        // 熵图 1×1、code=0xFFFF → 65536 组。硬上限 4096 必须在分配组数组之前拦截。
        var bitstream = BuildMetaStream(code: 0xFFFF, trailingBits: 16);
        var destination = new byte[4 * 4 * 4];

        // 预热同一解码路径（排除首次 JIT 分配对差值的污染）
        Assert.False(Vp8lDecoder.TryDecodeInto(BuildMetaStream(0xFFFF, 16), destination, 16, out _, out _));

        var before = GC.GetAllocatedBytesForCurrentThread();
        var ok = Vp8lDecoder.TryDecodeInto(bitstream, destination, 16, out _, out _);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.False(ok);
        Assert.Equal(Vp8lDecoder.Vp8lDecodeError.InvalidData, Vp8lDecoder.Error);
        Assert.True(allocated < 1_000_000, $"组数超限的流分配了 {allocated} B，应在组数组分配前失败");
    }

    [Fact]
    public void TryDecode_MetaGroupBitBudgetTooSmall_ReturnsInvalidData()
    {
        // code=100 → 101 组；每组五张 simple 表最少 20 位，剩余位不足即必失败。
        // 组数在硬上限内，触发的是位流前置校验。
        var bitstream = BuildMetaStream(code: 100, trailingBits: 0);
        var destination = new byte[4 * 4 * 4];

        var ok = Vp8lDecoder.TryDecodeInto(bitstream, destination, 16, out _, out _);

        Assert.False(ok);
        Assert.Equal(Vp8lDecoder.Vp8lDecodeError.InvalidData, Vp8lDecoder.Error);
    }

    [Fact]
    public void TryDecode_MetaTwoGroupsValid_DecodesPixels()
    {
        // 合法多组反例：code=1 → 主图两组，两组表都是单符号 0 表，4×4 像素应解出全 0。
        var bitstream = BuildMetaStream(code: 1, trailingBits: 512, withMainGroups: 2);
        var destination = new byte[4 * 4 * 4];

        var ok = Vp8lDecoder.TryDecodeInto(bitstream, destination, 16, out var width, out var height);

        Assert.True(ok, $"error={Vp8lDecoder.Error}");
        Assert.Equal(4, width);
        Assert.Equal(4, height);
        Assert.All(destination, b => Assert.Equal(0, b));
    }

    /// <summary>2×2 流：绿/蓝/透明度/距离四张单符号表，红表按参数取合法单符号或全零码长。</summary>
    private static byte[] Build2x2(bool validRed)
    {
        var w = new Vp8lBitWriter();
        w.Write(8, 0x2F);
        w.Write(14, 1);            // 宽 2
        w.Write(14, 1);            // 高 2
        w.Write(1, 0);             // alpha hint
        w.Write(3, 0);             // version 0
        w.Write(1, 0);             // 无变换
        w.Write(1, 0);             // 缓存关
        w.Write(1, 0);             // 单组
        WriteSimple(w, 0, wide: false);   // 绿
        if (validRed) WriteSimple(w, 0, wide: false);
        else WriteEmptyNormalCode(w);
        WriteSimple(w, 0, wide: false);   // 蓝
        WriteSimple(w, 0, wide: false);   // 透明度
        WriteSimple(w, 0, wide: false);   // 距离
        w.Write(16, 0);            // 尾部填充（单符号表不消费位，避免 AtEnd 提前判截断）
        return w.ToArray();
    }

    /// <summary>
    /// 4×4 流带 meta 熵图（1×1）。熵图像素的 code 字段 = (red &lt;&lt; 8) | green，
    /// 由两张绿/红表各自的单符号导出；主图随后按 <paramref name="withMainGroups"/> 组写表。
    /// </summary>
    private static byte[] BuildMetaStream(int code, int trailingBits, int withMainGroups = 0)
    {
        var w = new Vp8lBitWriter();
        w.Write(8, 0x2F);
        w.Write(14, 3);            // 宽 4
        w.Write(14, 3);            // 高 4
        w.Write(1, 0);             // alpha hint
        w.Write(3, 0);             // version 0
        w.Write(1, 0);             // 无变换
        w.Write(1, 0);             // 缓存关
        w.Write(1, 1);             // 使用 meta
        w.Write(3, 0);             // prefixBits = 2 → 熵图 1×1

        // 熵图子流：无缓存、无 meta、单组
        w.Write(1, 0);             // 熵图缓存关
        WriteSimple(w, code & 0xFF, wide: true);          // 绿 = code 低 8 位（literal 的 green 分量）
        WriteSimple(w, (code >> 8) & 0xFF, wide: true);   // 红 = code 高 8 位
        WriteSimple(w, 0, wide: false);                   // 蓝
        WriteSimple(w, 0, wide: false);                   // 透明度
        WriteSimple(w, 0, wide: false);                   // 距离

        // 熵图单符号表不消费位，组表读完子图即结束；此处不能再写填充，
        // 否则填充会落在主图组表的读取位置上。
        if (withMainGroups > 0)
        {
            for (var g = 0; g < withMainGroups; g++)
            {
                for (var t = 0; t < 5; t++) WriteSimple(w, 0, wide: false);
            }

            WriteZeros(w, trailingBits); // 主图解码尾部填充
        }

        return w.ToArray();
    }

    /// <summary>写若干零位（位写器单次最多 64 位，分段写）。</summary>
    private static void WriteZeros(Vp8lBitWriter w, int bits)
    {
        while (bits >= 16)
        {
            w.Write(16, 0);
            bits -= 16;
        }

        if (bits > 0) w.Write(bits, 0);
    }

    /// <summary>单符号 simple 码表：simple=1、单符号、符号位宽按需。</summary>
    private static void WriteSimple(Vp8lBitWriter w, int symbol, bool wide)
    {
        w.Write(1, 1);
        w.Write(1, 0);
        w.Write(1, wide ? 1 : 0);
        w.Write(wide ? 8 : 1, symbol);
    }

    /// <summary>全零码长表（normal 形态）：码长码的四个码长全为 0 → 空树，非满二叉树。</summary>
    private static void WriteEmptyNormalCode(Vp8lBitWriter w)
    {
        w.Write(1, 0);            // normal 形态
        w.Write(4, 0);            // numCodeLengths = 4
        w.Write(3, 0);
        w.Write(3, 0);
        w.Write(3, 0);
        w.Write(3, 0);            // 四个码长码字全零
    }

    /// <summary>VP8L 位流写入器（LSB 优先，与解码器读取顺序一致）。</summary>
    private sealed class Vp8lBitWriter
    {
        private readonly List<byte> _bytes = [];
        private ulong _buffer;
        private int _count;

        public void Write(int count, int value)
        {
            if (count == 0) return;
            _buffer |= ((ulong)(uint)value & ((1UL << count) - 1)) << _count;
            _count += count;
            while (_count >= 8)
            {
                _bytes.Add((byte)_buffer);
                _buffer >>= 8;
                _count -= 8;
            }
        }

        public byte[] ToArray()
        {
            if (_count > 0) _bytes.Add((byte)_buffer);
            return [.. _bytes];
        }
    }
}
