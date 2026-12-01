using ImgCs.Core;
using ImgCs.Core.Compression;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Core")]
public class CompressionOperationTests
{
    [Fact]
    public void CompressTo_Success_ReportsDoneAndCounts()
    {
        byte[] raw = [1, 2, 3, 4, 5];
        var destination = new byte[128];

        var result = ZlibCompressor.CompressTo(raw, destination, 0, destination.Length);

        Assert.Equal(OperationStatus.Done, result.Status);
        Assert.Equal(raw.Length, result.BytesConsumed);
        Assert.True(result.BytesWritten > 0);
        Assert.True(result.BytesWritten <= destination.Length);
    }

    [Fact]
    public void CompressTo_TooSmall_ReportsDestinationTooSmall()
    {
        byte[] raw = new byte[32 * 1024];
        new Random(7).NextBytes(raw);

        var result = ZlibCompressor.CompressTo(raw, [1], 0, 1);

        Assert.Equal(OperationStatus.DestinationTooSmall, result.Status);
        Assert.Equal(0, result.BytesWritten);
    }

    [Fact]
    public void CompressionOperation_RepresentsStreamingStatuses()
    {
        var needMore = new CompressionOperation(3, 0, OperationStatus.NeedMoreInput);
        var invalid = new CompressionOperation(0, 0, OperationStatus.InvalidData);

        Assert.Equal(3, needMore.BytesConsumed);
        Assert.Equal(OperationStatus.NeedMoreInput, needMore.Status);
        Assert.Equal(OperationStatus.InvalidData, invalid.Status);
    }
}
