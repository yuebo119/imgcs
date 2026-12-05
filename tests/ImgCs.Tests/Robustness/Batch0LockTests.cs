// 批 0 正确性止血的锁定测试（docs/api-architecture-plan-2026-12-05.md §3.2 C-1..C-7）。
// 每条断言对应一个此前会静默成功或抛异常的错误路径。
using System.Buffers.Binary;
using ImgCs.Codecs.Png;
using ImgCs.Codecs.Tiff;
using ImgCs.Core;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Robustness")]
public class Batch0LockTests
{
    // C-1：浮点 TIFF 编码在短源上必须返回 InvalidArgument，不能在中途 Slice 抛异常。
    [Fact]
    public void TiffFloat_ShortSource_ReturnsInvalidArgument()
    {
        var floats = new float[16];
        var destination = new byte[ImageCodec.GetMaxEncodedSizeFloat(4, 4, ImageFormat.Tiff)];

        var ok = ImageCodec.TryEncodeFloat(floats.AsSpan(0, 10), 4, 4, 4 * 4, TiffFloatEncodeOptions.Default, destination, out _, out var error);

        Assert.False(ok);
        Assert.Equal(EncodeError.InvalidArgument, error);
    }

    // C-2：IFD 里缺 ImageWidth(256)/ImageLength(257) 时错误码必须是 InvalidData，不是 None。
    [Fact]
    public void Tiff_MissingRequiredTag_ReturnsInvalidData()
    {
        // II + 42 + IFD@8；IFD 只有一条无关标签（Orientation=274），缺 256/257。
        var data = new byte[26];
        data[0] = (byte)'I';
        data[1] = (byte)'I';
        data[2] = 42;
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), 8);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(8), 1);   // 条目数
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(10), 274); // tag: Orientation
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(12), 3);   // type: SHORT
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(14), 1);    // count
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(18), 1);   // value
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(22), 0);    // 下一 IFD

        var ok = TiffParser.TryParse(data, out _, out var error);

        Assert.False(ok);
        Assert.NotEqual(DecodeError.None, error);
        Assert.Equal(DecodeError.InvalidData, error);
    }

    // C-3：qoi 必须校验 8 字节结束标记；缺标记按截断，尾部垃圾按内容非法。
    [Fact]
    public void Qoi_MissingEndMarker_ReturnsTruncated()
    {
        var qoi = EncodeQoi(2, 2);
        var truncated = qoi.AsSpan(0, qoi.Length - 8).ToArray();
        var destination = new byte[2 * 2 * 4];

        var ok = ImageCodec.TryDecodeInto(truncated, destination, 8, out _, out var error, DecodeOptions.Default);

        Assert.False(ok);
        Assert.Equal(DecodeError.Truncated, error);
    }

    [Fact]
    public void Qoi_TrailingGarbage_ReturnsInvalidData()
    {
        var qoi = EncodeQoi(2, 2);
        var padded = new byte[qoi.Length + 1];
        qoi.CopyTo(padded, 0);
        var destination = new byte[2 * 2 * 4];

        var ok = ImageCodec.TryDecodeInto(padded, destination, 8, out _, out var error, DecodeOptions.Default);

        Assert.False(ok);
        Assert.Equal(DecodeError.InvalidData, error);
    }

    // C-4：PNG 在块边界处缺 IEND 必须返回 Truncated。
    [Fact]
    public void Png_MissingIend_ReturnsTruncated()
    {
        using var stream = new MemoryStream();
        stream.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        WriteChunk(stream, "IHDR"u8, ihdr =>
        {
            BinaryPrimitives.WriteUInt32BigEndian(ihdr, 1);
            BinaryPrimitives.WriteUInt32BigEndian(ihdr[4..], 1);
            ihdr[8] = 8;
            ihdr[9] = 2; // RGB
        });
        WriteChunk(stream, "IDAT"u8, [0x78, 0x9C, 0x03, 0x00, 0x00, 0x00, 0x00, 0x01]);

        var ok = PngParser.TryParse(stream.ToArray(), out _, out var error);

        Assert.False(ok);
        Assert.Equal(DecodeError.Truncated, error);
    }

    // C-5：RLE8 数据在位图结束码之前耗尽必须返回 Truncated。
    [Fact]
    public void Bmp_Rle8WithoutEndMarker_ReturnsTruncated()
    {
        var data = BuildRle8WithoutEndMarker();
        var destination = new byte[4 * 4 * 4];

        var ok = ImageCodec.TryDecodeInto(data, destination, 16, out _, out var error, DecodeOptions.Default);

        Assert.False(ok);
        Assert.Equal(DecodeError.Truncated, error);
    }

    // C-6：只有文件头、没有图像块的 GIF 返回 Incomplete。
    [Fact]
    public void Gif_HeaderOnly_ReturnsIncomplete()
    {
        var data = new byte[13];
        "GIF89a"u8.CopyTo(data);
        data[6] = 1;
        data[7] = 0;
        data[8] = 1;
        data[9] = 0;
        var destination = new byte[4];

        var ok = ImageCodec.TryDecodeInto(data, destination, 4, out _, out var error, DecodeOptions.Default);

        Assert.False(ok);
        Assert.Equal(DecodeError.Incomplete, error);
    }

    // C-7：null 集合/流是调用方编程错误，抛 ArgumentNullException。
    [Fact]
    public void EnumerateFrames_NullCollection_Throws()
    {
        Assert.Throws<ArgumentNullException>(() =>
            ImageCodec.TryEnumerateFrames(ReadOnlyMemory<byte>.Empty, null!, out _, out _));
    }

    [Fact]
    public void DecodeStream_NullStream_Throws()
    {
        Assert.Throws<ArgumentNullException>(() =>
            ImageCodec.TryDecodeStream(null!, out _, out _, out _));
    }

    private static byte[] EncodeQoi(int width, int height)
    {
        var rgba = new byte[width * height * 4];
        rgba.AsSpan().Fill(255);
        var destination = new byte[ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Qoi)];
        Assert.True(
            ImageCodec.TryEncodeQoi(rgba, width, height, width * 4, destination, out var written, out var error),
            error.ToString());
        return destination.AsSpan(0, written).ToArray();
    }

    private static byte[] BuildRle8WithoutEndMarker()
    {
        var pixelData = new List<byte>();
        for (var row = 0; row < 4; row++) pixelData.AddRange([4, 0, 0, 0]); // run 4×索引0，行结束；无 00 01

        var paletteOffset = 54;
        var pixelOffset = paletteOffset + 2 * 4;
        var fileSize = pixelOffset + pixelData.Count;
        var bytes = new List<byte>();
        bytes.AddRange([(byte)'B', (byte)'M']);
        bytes.AddRange(BitConverter.GetBytes(fileSize));
        bytes.AddRange(new byte[4]);
        bytes.AddRange(BitConverter.GetBytes(pixelOffset));
        bytes.AddRange(BitConverter.GetBytes(40));
        bytes.AddRange(BitConverter.GetBytes(4));
        bytes.AddRange(BitConverter.GetBytes(4));
        bytes.AddRange(BitConverter.GetBytes((short)1));
        bytes.AddRange(BitConverter.GetBytes((short)8));
        bytes.AddRange(BitConverter.GetBytes(1)); // BI_RLE8
        bytes.AddRange(BitConverter.GetBytes(0));
        bytes.AddRange(new byte[16]);
        bytes.AddRange([0, 0, 0, 0]);
        bytes.AddRange([255, 255, 255, 0]);
        bytes.AddRange(pixelData);
        return bytes.ToArray();
    }

    private static void WriteChunk(Stream stream, ReadOnlySpan<byte> type, Action<Span<byte>> write)
    {
        var data = new byte[13];
        write(data);
        WriteChunk(stream, type, data);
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
}
