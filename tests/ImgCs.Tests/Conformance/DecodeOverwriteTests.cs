// 全写不变量（评审报告第 3 节）：解码分配路径改用 GC.AllocateUninitializedArray 后，
// 每个解码器必须写满目标缓冲，否则调用方会看到未初始化内存。本文件用两种预填充
// （0x00 与 0xCC，float 用 0 与 NaN）各解码一次，输出必须逐字节相等。
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Conformance")]
public class DecodeOverwriteTests
{
    private const int Width = 32;
    private const int Height = 32;

    private static byte[] OpaqueSource()
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, Width, Height, 0x0C0C);
        for (var i = 3; i < rgba.Length; i += 4) rgba[i] = 255;
        return rgba;
    }

    private static byte[] EncodeRgba(ImgCs.ImageFormat format, out int written)
    {
        var rgba = OpaqueSource();
        var bound = ImgCs.ImageCodec.GetMaxEncodedSize(Width, Height, format);
        var buffer = new byte[Math.Max(bound, 4096)];
        ImgCs.EncodeError error;
        var ok = format switch
        {
            ImgCs.ImageFormat.Jpeg => ImgCs.ImageCodec.TryEncodeJpeg(rgba, Width, Height, Width * 4, ImgCs.JpegEncodeOptions.Default, buffer, out written, out error),
            ImgCs.ImageFormat.Png => ImgCs.ImageCodec.TryEncodePng(rgba, Width, Height, Width * 4, ImgCs.PngEncodeOptions.Default, buffer, out written, out error),
            ImgCs.ImageFormat.Gif => ImgCs.ImageCodec.TryEncodeGif(rgba, Width, Height, Width * 4, ImgCs.GifEncodeOptions.Default, buffer, out written, out error),
            ImgCs.ImageFormat.Bmp => ImgCs.ImageCodec.TryEncodeBmp(rgba, Width, Height, Width * 4, ImgCs.BmpEncodeOptions.Default, buffer, out written, out error),
            ImgCs.ImageFormat.Tiff => ImgCs.ImageCodec.TryEncodeTiff(rgba, Width, Height, Width * 4, ImgCs.TiffEncodeOptions.Default, buffer, out written, out error),
            ImgCs.ImageFormat.Webp => ImgCs.ImageCodec.TryEncodeWebp(rgba, Width, Height, Width * 4, buffer, out written, out error),
            ImgCs.ImageFormat.Qoi => ImgCs.ImageCodec.TryEncodeQoi(rgba, Width, Height, Width * 4, buffer, out written, out error),
            ImgCs.ImageFormat.Tga => ImgCs.ImageCodec.TryEncodeTga(rgba, Width, Height, Width * 4, ImgCs.TgaEncodeOptions.Default, buffer, out written, out error),
            ImgCs.ImageFormat.Pbm => ImgCs.ImageCodec.TryEncodePbm(rgba, Width, Height, Width * 4, ImgCs.PbmEncodeOptions.Default, buffer, out written, out error),
            ImgCs.ImageFormat.Ico => ImgCs.ImageCodec.TryEncodeIco(rgba, Width, Height, Width * 4, buffer, out written, out error),
            ImgCs.ImageFormat.Cur => ImgCs.ImageCodec.TryEncodeCur(rgba, Width, Height, Width * 4, ImgCs.CurEncodeOptions.Default, buffer, out written, out error),
            _ => throw new ArgumentOutOfRangeException(nameof(format)),
        };

        Assert.True(ok, $"{format} 编码失败：{error}");
        return buffer.AsSpan(0, written).ToArray();
    }

    [Theory]
    [InlineData(ImgCs.ImageFormat.Png)]
    [InlineData(ImgCs.ImageFormat.Jpeg)]
    [InlineData(ImgCs.ImageFormat.Gif)]
    [InlineData(ImgCs.ImageFormat.Bmp)]
    [InlineData(ImgCs.ImageFormat.Tiff)]
    [InlineData(ImgCs.ImageFormat.Webp)]
    [InlineData(ImgCs.ImageFormat.Qoi)]
    [InlineData(ImgCs.ImageFormat.Tga)]
    [InlineData(ImgCs.ImageFormat.Pbm)]
    [InlineData(ImgCs.ImageFormat.Ico)]
    [InlineData(ImgCs.ImageFormat.Cur)]
    public void DecodeInto_OverwritesPrefilledDestination(ImgCs.ImageFormat format)
    {
        var encoded = EncodeRgba(format, out _);
        var zeroed = new byte[Width * Height * 4];
        var prefilled = new byte[Width * Height * 4];
        Array.Fill(prefilled, (byte)0xCC);

        Assert.True(ImgCs.ImageCodec.TryDecodeInto(encoded, zeroed, Width * 4, out _, out var firstError), firstError.ToString());
        Assert.True(ImgCs.ImageCodec.TryDecodeInto(encoded, prefilled, Width * 4, out _, out var secondError), secondError.ToString());
        Assert.Equal(zeroed, prefilled);
    }

    [Theory]
    [InlineData(ImgCs.PixelFormat.Gray8, 1)]
    [InlineData(ImgCs.PixelFormat.Rgb24, 3)]
    [InlineData(ImgCs.PixelFormat.Bgra32, 4)]
    public void DecodeInto_NonRgba32OverwritesPrefilledDestination(ImgCs.PixelFormat format, int bytesPerPixel)
    {
        var encoded = EncodeRgba(ImgCs.ImageFormat.Png, out _);
        var zeroed = new byte[Width * Height * bytesPerPixel];
        var prefilled = new byte[Width * Height * bytesPerPixel];
        Array.Fill(prefilled, (byte)0xCC);
        var options = new ImgCs.DecodeOptions { PixelFormat = format };

        Assert.True(ImgCs.ImageCodec.TryDecodeInto(encoded, zeroed, Width * bytesPerPixel, out _, out var firstError, options), firstError.ToString());
        Assert.True(ImgCs.ImageCodec.TryDecodeInto(encoded, prefilled, Width * bytesPerPixel, out _, out var secondError, options), secondError.ToString());
        Assert.Equal(zeroed, prefilled);
    }

    [Theory]
    [InlineData(ImgCs.ImageFormat.Tiff)]
    [InlineData(ImgCs.ImageFormat.Exr)]
    public void DecodeFloatInto_OverwritesPrefilledDestination(ImgCs.ImageFormat format)
    {        var rgba = new float[Width * Height * 4];
        for (var i = 0; i < rgba.Length; i++) rgba[i] = (i % 255) / 255f;

        var bound = ImgCs.ImageCodec.GetMaxEncodedSizeFloat(Width, Height, format);
        var buffer = new byte[Math.Max(bound, 4096)];
        ImgCs.EncodeError encodeError;
        bool encoded;
        int written;
        if (format == ImgCs.ImageFormat.Tiff)
        {
            encoded = ImgCs.ImageCodec.TryEncodeFloat(rgba, Width, Height, Width * 4, ImgCs.TiffFloatEncodeOptions.Default, buffer, out written, out encodeError);
        }
        else
        {
            encoded = ImgCs.ImageCodec.TryEncodeFloat(rgba, Width, Height, Width * 4, ImgCs.ExrEncodeOptions.Default, buffer, out written, out encodeError);
        }

        Assert.True(encoded, encodeError.ToString());
        var stream = buffer.AsSpan(0, written).ToArray();
        var zeroed = new float[Width * Height * 4];
        var prefilled = new float[Width * Height * 4];
        Array.Fill(prefilled, float.NaN);

        Assert.True(ImgCs.ImageCodec.TryDecodeFloatInto(stream, zeroed, Width * 4, out _, out var firstError), firstError.ToString());
        Assert.True(ImgCs.ImageCodec.TryDecodeFloatInto(stream, prefilled, Width * 4, out _, out var secondError), secondError.ToString());
        Assert.Equal(zeroed, prefilled);
    }

    [Fact]
    public void BmpRle8_EarlyEnd_LeavesDeterministicZeros()
    {
        // P0-B01：RLE8 在只编码 2 个像素后写位图结束码，剩余像素必须清空为确定值，
        // 不能保留 DecodeAllocate 未初始化数组的堆残留。
        const int width = 4;
        const int height = 4;
        var bmp = BuildRle8Bmp(width, height);
        var zeroed = new byte[width * height * 4];
        var prefilled = new byte[width * height * 4];
        Array.Fill(prefilled, (byte)0xCC);

        Assert.True(ImgCs.ImageCodec.TryDecodeInto(bmp, zeroed, width * 4, out _, out var firstError), firstError.ToString());
        Assert.True(ImgCs.ImageCodec.TryDecodeInto(bmp, prefilled, width * 4, out _, out var secondError), secondError.ToString());
        Assert.Equal(zeroed, prefilled);

        // bottom-up：首批像素写到第 3 行前两列（白色，索引 1），其余为 0。
        Assert.Equal(255, zeroed[(3 * width) * 4]);
        Assert.Equal(255, zeroed[(3 * width + 1) * 4]);
        Assert.Equal(0, zeroed[(3 * width + 2) * 4 + 3]);
        Assert.Equal(0, zeroed[3]);
    }

    /// <summary>手工构造 8bpp BI_RLE8 BMP：只写 2 个像素后立即 EOI。</summary>
    private static byte[] BuildRle8Bmp(int width, int height)
    {
        const int headerSize = 14 + 40;
        const int paletteSize = 2 * 4;
        var pixelOffset = headerSize + paletteSize;
        var data = new byte[pixelOffset + 4];
        data[0] = (byte)'B';
        data[1] = (byte)'M';
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(2), data.Length);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(10), pixelOffset);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(14), 40);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(18), width);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(22), height);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(26), 1);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(28), 8);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(30), 1); // BI_RLE8
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(34), 4);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(46), 2);
        // 调色板：索引 0 黑、索引 1 白（BGR + 保留）
        data[headerSize + 3] = 0;
        data[headerSize + 4] = 255;
        data[headerSize + 5] = 255;
        data[headerSize + 6] = 255;
        // RLE8：run 2 个索引 1，然后 EOI
        data[pixelOffset] = 2;
        data[pixelOffset + 1] = 1;
        data[pixelOffset + 2] = 0;
        data[pixelOffset + 3] = 1;
        return data;
    }

    [Theory]
    [InlineData(ImgCs.PixelFormat.Rgb24, 3)]
    [InlineData(ImgCs.PixelFormat.Gray8, 1)]
    public void DecodeInto_ScaledJpegOverwritesNonRgbaDestination(ImgCs.PixelFormat format, int bytesPerPixel)
    {
        // TP01/P0-G01：缩放解码器恒写 RGBA8 时，Rgb24/Gray8 直写曾按 3/1 B/像素校验后错位写出。
        // 锁定方式：与整图路径逐字节一致，且尾部无 0xCC 残留（全写不变量）。
        var jpeg = EncodeRgba(ImgCs.ImageFormat.Jpeg, out _);
        var options = new ImgCs.DecodeOptions { PixelFormat = format, ScaleDenom = 8 };
        var scaledWidth = (Width + 7) / 8;
        var scaledHeight = (Height + 7) / 8;
        var size = scaledWidth * scaledHeight * bytesPerPixel;

        var zeroed = new byte[size];
        var prefilled = new byte[size];
        Array.Fill(prefilled, (byte)0xCC);
        Assert.True(ImgCs.ImageCodec.TryDecodeInto(jpeg, zeroed, scaledWidth * bytesPerPixel, out var zeroInfo, out var firstError, options), firstError.ToString());
        Assert.True(ImgCs.ImageCodec.TryDecodeInto(jpeg, prefilled, scaledWidth * bytesPerPixel, out var preInfo, out var secondError, options), secondError.ToString());
        Assert.Equal(scaledWidth, zeroInfo.Width);
        Assert.Equal(scaledHeight, zeroInfo.Height);
        Assert.Equal(zeroInfo.Width, preInfo.Width);
        Assert.Equal(zeroed, prefilled);

        var expectedRgba = new byte[scaledWidth * scaledHeight * 4];
        Assert.True(ImgCs.ImageCodec.TryDecodeInto(jpeg, expectedRgba, scaledWidth * 4, out _, out var rgbaError, new ImgCs.DecodeOptions { ScaleDenom = 8 }), rgbaError.ToString());
        var expected = new byte[size];
        var expectedSpan = expected.AsSpan();
        var expectedSource = expectedRgba.AsSpan();
        for (var i = 0; i < scaledWidth * scaledHeight; i++)
        {
            var rgba = expectedSource.Slice(i * 4, 4);
            if (format == ImgCs.PixelFormat.Gray8)
            {
                // 中转路径的灰度取 R 通道（PixelOps.RgbaToGrayScalar 的既定语义），与直猜公式无关。
                expectedSpan[i] = rgba[0];
            }
            else
            {
                rgba[..3].CopyTo(expectedSpan.Slice(i * 3, 3));
            }
        }

        Assert.Equal(expected, zeroed);
    }
}
