// TP12（P1-G01）：BufferPool 三路径同权重 + 64 MB 档命中的锁定探针。
using ImgCs.Primitives.Memory;
using Xunit;

namespace ImgCs.Tests;

[Collection("BufferPool")]
[Trait("Category", "Core")]
public class Tp12BufferPoolTests
{
    [Fact]
    public void ConcurrentRentReturn_OutstandingReturnsToBaseline()
    {
        var before = BufferPool.OutstandingRentals;
        Parallel.For(0, 64, _ =>
        {
            for (var i = 0; i < 50; i++)
            {
                var small = BufferPool.Rent(4096);
                var large = BufferPool.Rent(8 << 20);
                BufferPool.Return(small);
                BufferPool.Return(large);
            }
        });

        Assert.Equal(before, BufferPool.OutstandingRentals);
    }

    [Fact]
    public void Large64MbTier_RentReturnRoundTrips()
    {
        var before = BufferPool.OutstandingRentals;
        var buffer = BufferPool.Rent(33 << 20);
        Assert.Equal(64 << 20, buffer.Length);
        BufferPool.Return(buffer);
        Assert.Equal(before, BufferPool.OutstandingRentals);
    }
}
