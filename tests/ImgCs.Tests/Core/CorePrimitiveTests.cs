using ImgCs.Core;
using ImgCs.Core.Huffman;
using ImgCs.Primitives.Memory;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Core")]
public class BitReaderTests
{
    [Fact]
    public void ReadsBitsMostSignificantFirst()
    {
        var reader = new EntropyBitReader([0b1010_1100]);
        Assert.True(reader.TryReadBits(3, out var first));
        Assert.Equal(0b101, first);
        Assert.True(reader.TryReadBits(5, out var second));
        Assert.Equal(0b0_1100, second);
    }

    [Fact]
    public void SkipsByteStuffingAfterFF()
    {
        // 0xFF 0x00 是字节填充，解码出 0xFF 数据。
        var reader = new EntropyBitReader([0xFF, 0x00, 0x80]);
        Assert.True(reader.TryReadBits(8, out var first));
        Assert.Equal(0xFF, first);
        Assert.True(reader.TryReadBits(1, out var second));
        Assert.Equal(1, second);
    }

    [Fact]
    public void StopsAtMarkerBoundary()
    {
        // 0xFF 0xD9 是 EOI 标记，位读取器必须拒绝继续提供位。
        var reader = new EntropyBitReader([0x12, 0xFF, 0xD9]);
        Assert.True(reader.TryReadBits(8, out var value));
        Assert.Equal(0x12, value);
        Assert.False(reader.TryReadBits(8, out _));
        Assert.True(reader.HitMarker);
        Assert.Equal(1, reader.MarkerOffset);
    }

    [Fact]
    public void TruncatedDataReturnsFalse()
    {
        var reader = new EntropyBitReader([0x01]);
        Assert.True(reader.TryReadBits(8, out _));
        Assert.False(reader.TryReadBits(1, out _));
    }

    [Fact]
    public void PositionTracksUnconsumedDataBytesAcrossStuffing()
    {
        var reader = new EntropyBitReader([0x12, 0xFF, 0x00, 0x34]);

        Assert.Equal(0, reader.Position);
        Assert.True(reader.TryReadBits(8, out var first));
        Assert.Equal(0x12, first);
        Assert.Equal(1, reader.Position); // 下一数据字节是 0xFF（其后的 0x00 是填充）

        Assert.True(reader.TryReadBits(3, out _));
        Assert.Equal(1, reader.Position); // 仍在 0xFF 字节内

        Assert.True(reader.TryReadBits(5, out _));
        Assert.Equal(3, reader.Position); // 填充 0x00 之后，下一数据字节在文件偏移 3

        Assert.True(reader.TryReadBits(8, out _));
        Assert.Equal(4, reader.Position); // 缓冲耗尽，指向段尾
    }

    [Fact]
    public void AlignToByteDiscardsPartialBits()
    {
        var reader = new EntropyBitReader([0b1111_0000, 0b1010_1010]);
        Assert.True(reader.TryReadBits(3, out _));
        reader.AlignToByte();
        Assert.True(reader.TryReadBits(8, out var value));
        Assert.Equal(0b1010_1010, value);
    }
}

[Trait("Category", "Core")]
public class HuffmanTests
{
    private static JpegHuffmanTable BuildSimpleTable()
    {
        // 码长 1/2/3 各一个码：0 → 'A'，10 → 'B'，110 → 'C'
        byte[] counts = [1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];
        byte[] values = [0x41, 0x42, 0x43];
        return JpegHuffmanTable.TryCreate(counts, values)!;
    }

    [Fact]
    public void DecodesCanonicalCodes()
    {
        var table = BuildSimpleTable();
        var reader = new EntropyBitReader([0b0101_1000]);

        Assert.True(table.TryDecode(ref reader, out var a));
        Assert.Equal(0x41, a);
        Assert.True(table.TryDecode(ref reader, out var b));
        Assert.Equal(0x42, b);
        Assert.True(table.TryDecode(ref reader, out var c));
        Assert.Equal(0x43, c);
    }

    [Fact]
    public void RejectsAllOnesCode()
    {
        // 单一 1 位码 '0' 合法；'1' 是保留的禁止码。
        byte[] counts = [1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];
        var table = JpegHuffmanTable.TryCreate(counts, [0x10])!;
        var reader = new EntropyBitReader([0b1000_0000]);

        Assert.False(table.TryDecode(ref reader, out _));
    }

    [Fact]
    public void InvalidTableCounts_ReturnNull()
    {
        byte[] counts = [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];
        Assert.Null(JpegHuffmanTable.TryCreate(counts, []));

        byte[] tooMany = [255, 255, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];
        Assert.Null(JpegHuffmanTable.TryCreate(tooMany, new byte[256]));
    }
}

[CollectionDefinition("BufferPool", DisableParallelization = true)]
public sealed class BufferPoolCollection
{
}

[Trait("Category", "Core")]
[Collection("BufferPool")]
public class BufferPoolTests
{
    [Fact]
    public void Rent_ReturnsBufferAtLeastRequestedSize()
    {
        var buffer = BufferPool.Rent(1000);
        try
        {
            Assert.True(buffer.Length >= 1000);
        }
        finally
        {
            BufferPool.Return(buffer);
        }
    }

    [Fact]
    public void Rent_Small_ReusesReturnedBuffer()
    {
        var first = BufferPool.Rent(4096);
        BufferPool.Return(first);
        var second = BufferPool.Rent(4096);
        try
        {
            Assert.Same(first, second);
        }
        finally
        {
            BufferPool.Return(second);
        }
    }

    [Fact]
    public void Return_ForeignArray_IsNotPooledAndCounted()
    {
        // D-1 锁定：非本池租出的数组归还时只计数，不入池；随后的租借不得把它复用出去。
        var before = BufferPool.ForeignReturns;
        var foreign = new byte[64];
        BufferPool.Return(foreign);
        Assert.Equal(before + 1, BufferPool.ForeignReturns);

        var rented = BufferPool.Rent(64);
        try
        {
            Assert.NotSame(foreign, rented);
        }
        finally
        {
            BufferPool.Return(rented);
        }
    }

    [Fact]
    public void Return_RentedArray_StillReusedAfterOwnershipCheck()
    {
        // 所有权表不得破坏正常复用路径。
        var first = BufferPool.Rent(8192);
        BufferPool.Return(first);
        var second = BufferPool.Rent(8192);
        try
        {
            Assert.Same(first, second);
        }
        finally
        {
            BufferPool.Return(second);
        }
    }

    [Fact]
    public void Rent_AboveArrayPoolLimit_UsesTierBuffer()
    {
        var buffer = BufferPool.Rent((2 << 20) + 1); // 2 MB + 1
        try
        {
            Assert.Equal(4 << 20, buffer.Length);
        }
        finally
        {
            BufferPool.Return(buffer);
        }
    }

    [Fact]
    public void Rent_AboveTopTier_AllocatesExactLengthAndCountsOverflow()
    {
        // TP12：最高档升至 64 MB，超顶用例改用 65 MB（原 40 MB 现落在 64 MB 档内命中池块）。
        var before = BufferPool.OverflowRentals;
        var buffer = BufferPool.Rent(65 << 20);
        try
        {
            Assert.Equal(65 << 20, buffer.Length);
            Assert.True(BufferPool.OverflowRentals > before);
        }
        finally
        {
            BufferPool.Return(buffer);
        }
    }

    [Fact]
    public void RentReturn_LeavesNoOutstandingRentals()
    {
        var before = BufferPool.OutstandingRentals;
        var small = BufferPool.Rent(1024);
        var tier = BufferPool.Rent(8 << 20);
        BufferPool.Return(small);
        BufferPool.Return(tier);
        Assert.Equal(before, BufferPool.OutstandingRentals);
    }

    [Fact]
    public void TierBuffer_IsRecycledAfterPoolIsDrained()
    {
        // 回归（2026-11-21）：旧「借出计数」记账在池命中一次后转负，归还被 remaining<0 丢弃，
        // 池被清空一次就再也收不回块——PNG 解码因此每轮重新分配整份中间缓冲。
        // 判据不是「池非空」（可能被别的用例填充），而是「清空后重新借还一次，池又能收块」。
        BufferPool.ClearPool();
        var first = BufferPool.Rent(8 << 20);
        BufferPool.Return(first);
        Assert.True(BufferPool.PooledTierBuffers > 0, "首次归还未进池");

        BufferPool.ClearPool();
        Assert.Equal(0, BufferPool.PooledTierBuffers);

        var second = BufferPool.Rent(8 << 20);
        BufferPool.Return(second);
        Assert.True(BufferPool.PooledTierBuffers > 0, "池被清空一次后收不回块（记账缺陷复发）");

        // 同一块必须能再借出：借出后池内少一块，归还后补回。
        var pooled = BufferPool.PooledTierBuffers;
        var third = BufferPool.Rent(8 << 20);
        Assert.Equal(pooled - 1, BufferPool.PooledTierBuffers);
        BufferPool.Return(third);
        Assert.Equal(pooled, BufferPool.PooledTierBuffers);
    }

    [Fact]
    public void Rent_ReturnsAtLeastRequestedLength_EvenWhenTierIsFull()
    {
        // 容量前提回归（2026-11-21）：PNG 编码用不可扩展的 MemoryStream(buffer, writable)，
        // 依赖「返回长度 ≥ 请求」（压缩输出可达 raw×1.25）。超限路径必须仍返回档位尺寸，
        // 不能退化成 new byte[minimumSize]。
        BufferPool.ClearPool();
        var held = new List<byte[]>();
        try
        {
            for (var i = 0; i < 8; i++) held.Add(BufferPool.Rent(3 << 20));
            foreach (var buffer in held) Assert.True(buffer.Length >= (3 << 20), "返回长度小于请求");
        }
        finally
        {
            foreach (var buffer in held) BufferPool.Return(buffer);
            BufferPool.ClearPool();
        }
    }
    [Fact]
    public void RentWithView_ExposesOnlyRequestedLength()
    {
        var buffer = BufferPool.Rent(1000, out var requested);
        try
        {
            Assert.Equal(1000, requested.Length);
            Assert.True(buffer.Length >= requested.Length);
            requested[0] = 123;
            Assert.Equal(123, buffer[0]);
        }
        finally
        {
            BufferPool.Return(buffer);
        }
    }

    [Fact]
    public void RentWithView_ReturnRestoresOutstandingCount()
    {
        var before = BufferPool.OutstandingRentals;
        var buffer = BufferPool.Rent(1000, out var requested);
        requested.Fill(255);
        BufferPool.Return(buffer);
        Assert.Equal(before, BufferPool.OutstandingRentals);
    }

#if DEBUG
    [Fact]
    public void Return_ForeignArrayTwice_Throws()
    {
        var foreign = new byte[1024];
        BufferPool.Return(foreign);
        Assert.Throws<InvalidOperationException>(() => BufferPool.Return(foreign));
    }

    [Fact]
    public async Task Return_ConcurrentForeignDuplicate_OneCallerFails()
    {
        var foreign = new byte[1024];
        using var barrier = new Barrier(2);
        var first = Task.Run(() =>
        {
            barrier.SignalAndWait();
            return ReturnWithoutThrow(foreign);
        });
        var second = Task.Run(() =>
        {
            barrier.SignalAndWait();
            return ReturnWithoutThrow(foreign);
        });

        var results = await Task.WhenAll(first, second);
        Assert.NotEqual(results[0], results[1]);
    }

    private static bool ReturnWithoutThrow(byte[] buffer)
    {
        try
        {
            BufferPool.Return(buffer);
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    [Fact]
    public void Return_SameBufferTwice_Throws()
    {
        var buffer = BufferPool.Rent(1024);
        BufferPool.Return(buffer);

        Assert.Throws<InvalidOperationException>(() => BufferPool.Return(buffer));
    }

    [Fact]
    public async Task Return_ConcurrentDuplicate_OneCallerFails()
    {
        var buffer = BufferPool.Rent(1024);
        var first = Task.Run(() =>
        {
            try
            {
                BufferPool.Return(buffer);
                return true;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        });
        var second = Task.Run(() =>
        {
            try
            {
                BufferPool.Return(buffer);
                return true;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        });

        var results = await Task.WhenAll(first, second);
        Assert.NotEqual(results[0], results[1]);
    }

    [Fact]
    public void Return_AfterExceptionPath_DoesNotTriggerOwnershipGuard()
    {
        var before = BufferPool.OutstandingRentals;
        var rented = BufferPool.Rent(1024);
        try
        {
            throw new InvalidOperationException("模拟处理失败");
        }
        catch (InvalidOperationException ex) when (ex.Message == "模拟处理失败")
        {
        }
        finally
        {
            BufferPool.Return(rented);
        }

        Assert.Equal(before, BufferPool.OutstandingRentals);
    }
#endif
}

[Trait("Category", "Core")]
public class Crc32Tests
{
    [Fact]
    public void MatchesKnownCheckVector()
    {
        // CRC-32/ISO-HDLC 的标准检验值："123456789" 必须得 0xCBF43926
        Assert.Equal(0xCBF43926u, Crc32.Compute("123456789"u8));
        Assert.Equal(0u, Crc32.Compute(ReadOnlySpan<byte>.Empty));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(63)]
    [InlineData(64)]
    [InlineData(65)]
    [InlineData(255)]
    [InlineData(4096)]
    [InlineData(65537)]
    public void MatchesBytewiseReference(int length)
    {
        // 长度覆盖表法/折叠切换点（64）、16 字节块边界与各种尾部余量
        var data = new byte[length];
        var state = 0x9E3779B9u;
        for (var i = 0; i < length; i++)
        {
            state = state * 1664525 + 1013904223;
            data[i] = (byte)(state >> 24);
        }

        Assert.Equal(Crc32.ComputeBytewise(data), Crc32.Compute(data));
    }

    [Theory]
    [InlineData(64)]
    [InlineData(65)]
    [InlineData(1000)]
    [InlineData(65537)]
    public void BothPaths_AgreeWithBytewise(int length)
    {
        // 折叠与表法两条路径分别与逐字节参考对齐；折叠关闭时也必须一致
        var data = new byte[length];
        var state = 0xC2B2AE35u;
        for (var i = 0; i < length; i++)
        {
            state = state * 1664525 + 1013904223;
            data[i] = (byte)(state >> 24);
        }

        var expected = Crc32.ComputeBytewise(data);
        Crc32.FoldEnabled = true;
        Assert.Equal(expected, Crc32.Compute(data));
        Crc32.FoldEnabled = false;
        Assert.Equal(expected, Crc32.Compute(data));
        Crc32.FoldEnabled = true;
    }

    [Fact]
    public void IncrementalUpdate_MatchesOneShot()
    {
        // 增量累加语义：随机分段（含小于折叠阈值的碎片）与一次性计算结果一致
        var data = new byte[8192];
        var state = 12345u;
        for (var i = 0; i < data.Length; i++)
        {
            state = state * 1664525 + 1013904223;
            data[i] = (byte)(state >> 24);
        }

        var expected = Crc32.ComputeBytewise(data);
        var accumulator = 0xFFFFFFFFu;
        var offset = 0;
        var chunk = 1;
        while (offset < data.Length)
        {
            var size = Math.Min(chunk, data.Length - offset);
            accumulator = Crc32.Update(accumulator, data.AsSpan(offset, size));
            offset += size;
            chunk = chunk % 4093 + 1;
        }

        Assert.Equal(expected, ~accumulator);
    }
}

[Trait("Category", "Core")]
public class DestinationGuardTests
{
    [Fact]
    public void Ensure_LastRowDoesNotRequireStridePadding()
    {
        const int width = 3;
        const int height = 2;
        const int stride = width * 4 + 7;
        var required = (long)stride * (height - 1) + width * 4;
        var destination = new byte[required];

        Assert.True(DestinationGuard.Ensure(destination, stride, width, height, out var error));
        Assert.Equal(DecodeError.None, error);
    }

    [Fact]
    public void Ensure_OneByteShort_Fails()
    {
        const int width = 3;
        const int height = 2;
        const int stride = width * 4 + 7;
        var required = (long)stride * (height - 1) + width * 4;
        var destination = new byte[required - 1];

        Assert.False(DestinationGuard.Ensure(destination, stride, width, height, out var error));
        Assert.Equal(DecodeError.DestinationTooSmall, error);
    }

    [Fact]
    public void Ensure_StrideBelowRowWidth_Fails()
    {
        var destination = new byte[1024];
        Assert.False(DestinationGuard.Ensure(destination, 11, 3, 2, out var error));
        Assert.Equal(DecodeError.DestinationTooSmall, error);
    }

    [Fact]
    public void Ensure_RequiredLengthCalculationDoesNotOverflowInt()
    {
        const int width = 65535;
        const int height = 65535;
        var destination = Array.Empty<byte>();

        Assert.False(DestinationGuard.Ensure(destination, width * 4, width, height, out var error));
        Assert.Equal(DecodeError.DestinationTooSmall, error);
    }
}
