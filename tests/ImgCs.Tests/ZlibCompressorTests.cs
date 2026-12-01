using ImgCs.Core;
using ImgCs.Core.Memory;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Core")]
public class ZlibCompressorTests
{
    [Fact]
    public void TryCompressTo_NegativeOffsetOrCount_ReturnsFalse()
    {
        var destination = new byte[1024];
        Assert.False(ZlibCompressor.TryCompressTo([1, 2, 3], destination, -1, 3, out _));
        Assert.False(ZlibCompressor.TryCompressTo([1, 2, 3], destination, 0, -1, out _));
    }

    [Fact]
    public void TryCompressTo_OverflowingRange_ReturnsFalse()
    {
        var destination = new byte[1024];
        Assert.False(ZlibCompressor.TryCompressTo([1, 2, 3], destination, int.MaxValue, 16, out _));
    }

    [Fact]
    public void TryCompressTo_MatchesCompressProduct()
    {
        var raw = new byte[32 * 1024];
        new Random(7).NextBytes(raw);
        var rented = ZlibCompressor.Compress(raw, out var expectedLength);
        byte[] expected;
        try
        {
            expected = rented.AsSpan(0, expectedLength).ToArray();
        }
        finally
        {
            BufferPool.Return(rented);
        }

        var destination = new byte[raw.Length + raw.Length / 100 + 1024];
        Assert.True(ZlibCompressor.TryCompressTo(raw, destination, 0, destination.Length, out var actualLength));
        Assert.Equal(expected, destination.AsSpan(0, actualLength).ToArray());
    }
}
