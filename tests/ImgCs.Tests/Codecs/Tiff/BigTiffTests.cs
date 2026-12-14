// BigTIFF（ADR-020）测试：头部结构、IFD 条目布局（20 字节/8 字节计数）、LONG8 偏移。
// 用测试侧构造器生成最小合法 BigTIFF，避免依赖外部工具。
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Tiff")]
public class BigTiffTests
{
    [Fact]
    public void BigTiff_DecodesWithSamePixelsAsClassic()
    {
        const int width = 6;
        const int height = 4;
        var rgb = BuildRgb(width, height, 200, 100, 50);

        var classic = MultiPageTiffWriter.Write([(rgb, width, height)]);
        var big = BigTiffWriter.Write([(rgb, width, height)], bigEndian: false);

        Assert.True(ImageCodec.TryDecode(classic, out var classicPixels, out var classicInfo, out var e1), e1.ToString());
        Assert.True(ImageCodec.TryDecode(big, out var bigPixels, out var bigInfo, out var e2), $"BigTIFF: {e2}");

        Assert.Equal(classicInfo.Width, bigInfo.Width);
        Assert.Equal(classicInfo.Height, bigInfo.Height);
        Assert.Equal(classicPixels, bigPixels);
    }

    [Fact]
    public void BigTiff_BigEndian_Decodes()
    {
        const int width = 5;
        const int height = 3;
        var rgb = BuildRgb(width, height, 10, 20, 30);
        var big = BigTiffWriter.Write([(rgb, width, height)], bigEndian: true);

        Assert.True(ImageCodec.TryDecode(big, out var pixels, out var info, out var error), error.ToString());
        Assert.Equal(width, info.Width);
        Assert.Equal(height, info.Height);
    }

    [Fact]
    public void BigTiff_MultiPage_CountsPages()
    {
        const int width = 4;
        const int height = 4;
        var big = BigTiffWriter.Write(
        [
            (BuildRgb(width, height, 255, 0, 0), width, height),
            (BuildRgb(width, height, 0, 255, 0), width, height),
        ], bigEndian: false);

        Assert.True(ImageCodec.TryReadPageCount(big, out var count, out var error), error.ToString());
        Assert.Equal(2, count);
    }

    [Fact]
    public void BigTiff_ReadsOrientationAndIccFromIfd0()
    {
        // 审计修复锁定（2026-12-14）：TiffMetadata 曾只认魔数 42 与 12 字节条目，
        // BigTIFF 的方向与 ICC 恒报缺失。构造 2 条目最小 BigTIFF（20 字节条目、8 字节计数）。
        var data = new byte[16 + 8 + 2 * 20 + 8];
        data[0] = (byte)'I'; data[1] = (byte)'I';
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(2), 43);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4), 8);
        System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(8), 16); // IFD0@16
        System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(16), 2); // 2 条目

        var e0 = 24;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(e0), 274);      // Orientation
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(e0 + 2), 3);    // SHORT
        System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(e0 + 4), 1);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(e0 + 12), 6);   // 值内联

        var e1 = 44;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(e1), 34675);    // ICC
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(e1 + 2), 1);    // BYTE
        System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(e1 + 4), 4);
        "abcd"u8.CopyTo(data.AsSpan(e1 + 12));                                                     // 4 字节内联

        Assert.True(ImageCodec.TryReadMetadata(data, out var metadata, out var error), error.ToString());
        Assert.Equal(6, metadata.Orientation);
        Assert.True(metadata.HasIccProfile);
        Assert.Equal("abcd"u8.ToArray(), metadata.IccProfile.ToArray());
    }

    [Fact]
    public void ReadOrientation_PerPage_ReadsTargetIfd()
    {
        // 审计修复锁定（2026-12-14，C-16）：两页 IFD 各自声明方向，按页读取须返回该页值。
        var data = new byte[88];
        data[0] = (byte)'I'; data[1] = (byte)'I';
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(2), 43);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4), 8);
        System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(8), 16);   // IFD0@16

        void WriteOrientationIfd(int at, ushort orientation, long next)
        {
            System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(at), 1);        // 1 条目
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(at + 8), 274); // Orientation
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(at + 10), 3);  // SHORT
            System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(at + 12), 1);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(at + 20), orientation);
            System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(at + 28), next);
        }

        WriteOrientationIfd(16, 6, 52);
        WriteOrientationIfd(52, 8, 0);

        Assert.Equal(6, ImgCs.Codecs.Tiff.TiffMetadata.ReadOrientation(data, 0));
        Assert.Equal(8, ImgCs.Codecs.Tiff.TiffMetadata.ReadOrientation(data, 1));
    }

    [Fact]
    public void BigTiff_SinglePageEntry_StillRejectsMultiPage()
    {
        // 回归：既有 TryDecode 对 BigTIFF 多页仍返回 UnsupportedFeature。
        const int width = 4;
        const int height = 4;
        var big = BigTiffWriter.Write(
        [
            (BuildRgb(width, height, 1, 2, 3), width, height),
            (BuildRgb(width, height, 4, 5, 6), width, height),
        ], bigEndian: false);

        Assert.False(ImageCodec.TryDecode(big, out _, out _, out var error));
        Assert.Equal(DecodeError.UnsupportedFeature, error);
    }

    [Fact]
    public void BigTiff_Truncated_ReturnsTruncated()
    {
        var big = BigTiffWriter.Write([(BuildRgb(4, 4, 1, 1, 1), 4, 4)], bigEndian: false);
        var truncated = big.AsSpan(0, 10).ToArray();

        Assert.False(ImageCodec.TryDecode(truncated, out _, out _, out var error));
        Assert.True(error is DecodeError.Truncated or DecodeError.InvalidData, error.ToString());
    }

    [Fact]
    public void ClassicTiff_StillDecodesAfterLayoutRefactor()
    {
        // 回归：TiffLayout 重构后经典 TIFF 行为不变。
        const int width = 7;
        const int height = 5;
        var rgb = BuildRgb(width, height, 90, 80, 70);
        var classic = MultiPageTiffWriter.Write([(rgb, width, height)]);

        Assert.True(ImageCodec.TryDecode(classic, out var pixels, out var info, out var error), error.ToString());
        Assert.Equal(width, info.Width);
        Assert.Equal(height, info.Height);

        for (var i = 0; i < width * height; i++)
        {
            Assert.Equal(90, pixels[i * 4]);
            Assert.Equal(80, pixels[i * 4 + 1]);
            Assert.Equal(70, pixels[i * 4 + 2]);
        }
    }

    private static byte[] BuildRgb(int width, int height, byte r, byte g, byte b)
    {
        var rgb = new byte[width * height * 3];
        for (var i = 0; i < width * height; i++)
        {
            rgb[i * 3] = r;
            rgb[i * 3 + 1] = g;
            rgb[i * 3 + 2] = b;
        }

        return rgb;
    }
}
