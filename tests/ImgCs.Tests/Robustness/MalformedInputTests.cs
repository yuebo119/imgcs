using System.Buffers.Binary;
using ImgCs.Codecs.Png;
using ImgCs.Core;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Robustness")]
public class MalformedInputTests
{
    [Fact]
    public void Png_PaletteWithoutPlte_ReturnsInvalidData()
    {
        var data = BuildPalettePngWithoutPlte();
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, data[..8].ToArray());

        var ok = PngParser.TryParse(data, out _, out var error);

        Assert.False(ok);
        Assert.Equal(DecodeError.InvalidData, error);
    }

    [Fact]
    public void Tga_OneByteColorMapEntry_ReturnsInvalidData()
    {
        var data = new byte[20];
        data[1] = 1; // color map type
        data[2] = 1; // color-mapped image
        data[5] = 1; // one color map entry
        data[7] = 8; // one byte per entry
        data[12] = 1; // width
        data[14] = 1; // height
        data[16] = 8; // pixel index depth
        data[19] = 0; // pixel index

        var ok = ImageCodec.TryDecodeInto(data, new byte[4], 4, out _, out var error, DecodeOptions.Default);

        Assert.False(ok);
        Assert.Equal(DecodeError.InvalidData, error);
    }

    private static byte[] BuildPalettePngWithoutPlte()
    {
        using var stream = new MemoryStream();
        stream.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
        WriteChunk(stream, "IHDR"u8, ihdr =>
        {
            BinaryPrimitives.WriteUInt32BigEndian(ihdr, 1);
            BinaryPrimitives.WriteUInt32BigEndian(ihdr[4..], 1);
            ihdr[8] = 8; // bit depth
            ihdr[9] = 3; // color type: palette
            ihdr[10] = 0;
            ihdr[11] = 0;
            ihdr[12] = 0;
        });
        WriteChunk(stream, "IDAT"u8, [0x78, 0x9C, 0x03, 0x00, 0x00, 0x00, 0x00, 0x01]);
        WriteChunk(stream, "IEND"u8, []);
        return stream.ToArray();
    }

    private static void WriteChunk(Stream stream, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(length, (uint)data.Length);
        stream.Write(length);
        stream.Write(type);
        stream.Write(data);
        Span<byte> crcBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBytes, Crc32.Compute(type, data));
        stream.Write(crcBytes);
    }

    private static void WriteChunk(Stream stream, ReadOnlySpan<byte> type, Action<Span<byte>> write)
    {
        var data = new byte[13];
        write(data);
        WriteChunk(stream, type, data);
    }
}
