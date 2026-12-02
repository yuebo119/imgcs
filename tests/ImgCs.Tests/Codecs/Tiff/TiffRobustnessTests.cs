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
