using System.Buffers.Binary;
using ImgCs.Codecs.Tiff;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Tiff")]
public class TiffRobustnessTests
{
    [Fact]
    public void TryParse_OverflowingIfdOffset_ReturnsTruncated()
    {
        var data = new byte[8];
        data[0] = (byte)'I';
        data[1] = (byte)'I';
        data[2] = 42;
        data[4] = 0xFF;
        data[5] = 0xFF;
        data[6] = 0xFF;
        data[7] = 0x7F;

        var ok = TiffParser.TryParse(data, out _, out var error);

        Assert.False(ok);
        Assert.Equal(DecodeError.Truncated, error);
    }

    [Fact]
    public void TryDecode_OverflowingStripRange_ReturnsTruncated()
    {
        var file = new TiffPlan
        {
            Width = 1,
            Height = 1,
            BitsPerSample = 8,
            SamplesPerPixel = 3,
            Compression = 1,
            RowsPerStrip = 1,
            StripOffsets = new TiffValues([0xFF, 0xFF, 0xFF, 0x7F], 4, true),
            StripByteCounts = new TiffValues([16, 0, 0, 0], 4, true),
        };

        var ok = TiffDecoder.TryDecode(file, new byte[16], new byte[4], 4, out var error);

        Assert.False(ok);
        Assert.Equal(DecodeError.Truncated, error);
    }

    [Fact]
    public void TryParse_NegativeEntryCount_ReturnsInvalidData()
    {
        // BigTIFF 头：首个 IFD 偏移落在文件内，但条目计数为 -1（0xFFFF...）。
        // 旧检查 entryCount == 0 放行负数，随后 nextIfdPosition 为负并崩溃。
        var data = new byte[64];
        data[0] = (byte)'I';
        data[1] = (byte)'I';
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(2), 43); // BigTIFF
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4), 8);
        BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(8), 16);  // 首 IFD@16
        BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(16), -1);  // entryCount = -1

        var ok = TiffParser.TryParse(data, out _, out var error);

        Assert.False(ok);
        Assert.Equal(DecodeError.Truncated, error);
    }

    [Fact]
    public void TryParsePage_NegativeCountAtSkippedPage_ReturnsInvalidData()
    {
        // 两页 BigTIFF：第二页（被跳过页）的条目计数在页链遍历时须拒绝负数，
        // 旧检查 countAtPage == 0 放行，随后 nextPosition 为负崩溃于 ReadInt64。
        var data = new byte[512];
        data[0] = (byte)'I';
        data[1] = (byte)'I';
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(2), 43);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4), 8);
        BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(8), 16); // 第一页 IFD@16
        BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(16), 0); // 第一页 entryCount=0 -> 先被拒
        var ok = TiffParser.TryParsePage(data, 1, requireSinglePage: false, out _, out var error);
        Assert.False(ok);
        Assert.Equal(DecodeError.InvalidData, error);

        // 第一页合法（空条目表），第二页计数为负。
        BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(16), 1); // 第一页 1 条目
        const int secondIfd = 16 + 8 + 1 * 20 + 8; // 52
        BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(16 + 8 + 20), secondIfd); // nextIFD
        BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(secondIfd), -2);          // 第二页负计数
        ok = TiffParser.TryParsePage(data, 1, requireSinglePage: false, out _, out error);
        Assert.False(ok);
        Assert.Equal(DecodeError.Truncated, error);
    }

    [Fact]
    public void TryDecode_NoStripsOrTiles_ReturnsInvalidData()
    {
        var file = new TiffPlan
        {
            Width = 1,
            Height = 1,
            BitsPerSample = 8,
            SamplesPerPixel = 3,
            Compression = 1,
            RowsPerStrip = 1,
        };

        var ok = TiffDecoder.TryDecode(file, [0, 0, 0], new byte[4], 4, out var error);

        Assert.False(ok);
        Assert.Equal(DecodeError.InvalidData, error);
    }
}
