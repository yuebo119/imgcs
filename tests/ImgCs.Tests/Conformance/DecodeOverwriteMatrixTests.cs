// TP01/TP02（P0-G01/P0-G02/P2-G03）：门面判定收口的锁定矩阵。
// 方向语义参照 OrientationPngWebpTests 的手工逆映射（不依赖实现内 OrientationTransform）。
using System.IO.Compression;
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Conformance")]
public class DecodeOverwriteMatrixTests
{
    private const int Width = 6;
    private const int Height = 4;

    [Theory]
    [InlineData(ImgCs.PixelFormat.Rgb24, 3)]
    [InlineData(ImgCs.PixelFormat.Gray8, 1)]
    public void DecodeInto_OrientationNonRgba32_RotatesAndFullyWrites(ImgCs.PixelFormat format, int bytesPerPixel)
    {
        // P0-G02：PNG 非 Rgba32 直写曾绕过方向判定，方向 6 下宽高不互换且像素未转正。
        var png = InsertPngOrientation(EncodePngGray(), 6);
        var options = new DecodeOptions { PixelFormat = format, ApplyOrientation = true };
        var destination = new byte[Height * Width * bytesPerPixel];
        Array.Fill(destination, (byte)0xCC);

        Assert.True(ImageCodec.TryDecodeInto(png, destination, Height * bytesPerPixel, out var info, out var error, options), error.ToString());
        Assert.Equal(Height, info.Width);
        Assert.Equal(Width, info.Height);
        Assert.DoesNotContain((byte)0xCC, destination);

        // 期望：无方向的 Rgb24/Gray8 解码后按方向 6 的逆映射逐像素取样。
        Assert.True(ImageCodec.TryDecodeInto(png, new byte[Width * Height * bytesPerPixel], Width * bytesPerPixel, out var plainInfo, out var plainError, new DecodeOptions { PixelFormat = format }), plainError.ToString());
        Assert.Equal(Width, plainInfo.Width);
        var plain = new byte[Width * Height * bytesPerPixel];
        Assert.True(ImageCodec.TryDecodeInto(png, plain, Width * bytesPerPixel, out _, out _, new DecodeOptions { PixelFormat = format }));
        for (var y = 0; y < Width; y++)
        {
            for (var x = 0; x < Height; x++)
            {
                var (sourceX, sourceY) = Orientation6Source(x, y);
                var expected = plain.AsSpan(sourceY * (Width * bytesPerPixel) + sourceX * bytesPerPixel, bytesPerPixel);
                var actual = destination.AsSpan(y * (Height * bytesPerPixel) + x * bytesPerPixel, bytesPerPixel);
                Assert.True(expected.SequenceEqual(actual), $"方向像素 ({x},{y}) 不匹配");
            }
        }
    }

    [Fact]
    public void DecodeInto_JpegRgb24_Orientation6_RotatesAndSwapsDimensions()
    {
        // P0-G02 的 JPEG 直写同族：Rgb24 直写入口曾绕过方向判定。
        var jpeg = InsertJpegOrientation(EncodeJpegRgb(), 6);
        var options = new DecodeOptions { PixelFormat = PixelFormat.Rgb24, ApplyOrientation = true };
        var destination = new byte[Height * Width * 3];
        Array.Fill(destination, (byte)0xCC);

        Assert.True(ImageCodec.TryDecodeInto(jpeg, destination, Height * 3, out var info, out var error, options), error.ToString());
        Assert.Equal(Height, info.Width);
        Assert.Equal(Width, info.Height);
        Assert.DoesNotContain((byte)0xCC, destination);
    }

    [Fact]
    public void Decode_Png16_Gray16_ApplyOrientation_ExplicitlyRejected()
    {
        // P0-G02 的分配路径同族：16 位方向转正没有无损管线（中转是 8 位 RGBA），
        // 显式拒绝而非静默降位或未转正输出；无损转正随 TP13 的 16 位管线接入。
        var png = BuildPng16Gray();
        png = InsertPngOrientation(png, 6);
        var options = new DecodeOptions { PixelFormat = PixelFormat.Gray16, ApplyOrientation = true };

        Assert.False(ImageCodec.TryDecode(png, out var pixels, out _, out var error, options));
        Assert.Equal(DecodeError.UnsupportedFeature, error);
        Assert.Empty(pixels);
    }

    [Fact]
    public void DecodeFloat_CancelledToken_ReturnsCancelled()
    {
        // P2-G03：float 入口曾不对称——byte 域先行判取消，float 域无检查。
        var encoded = EncodeFloatTiff();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var options = new DecodeOptions { CancellationToken = cts.Token };

        Assert.False(ImageCodec.TryDecodeFloat(encoded, out var pixels, out _, out var error, options));
        Assert.Equal(DecodeError.Cancelled, error);
        Assert.Empty(pixels);

        Assert.False(ImageCodec.TryDecodeFloatInto(encoded, new float[Width * Height * 4], Width * 4, out _, out var intoError, options));
        Assert.Equal(DecodeError.Cancelled, intoError);
    }

    private static (int X, int Y) Orientation6Source(int x, int y) => (y, Height - 1 - x);

    private static byte[] EncodePngGray()
    {
        var rgba = new byte[Width * Height * 4];
        for (var y = 0; y < Height; y++)
        for (var x = 0; x < Width; x++)
        {
            var offset = (y * Width + x) * 4;
            var value = (byte)(10 + x + y * Width);
            rgba[offset] = value;
            rgba[offset + 1] = (byte)(value + 40);
            rgba[offset + 2] = (byte)(value + 80);
            rgba[offset + 3] = 255;
        }

        var destination = new byte[ImageCodec.GetMaxEncodedSize(Width, Height, ImageFormat.Png)];
        Assert.True(ImageCodec.TryEncodePng(rgba, Width, Height, Width * 4, PngEncodeOptions.Default, destination, out var written, out var error), error.ToString());
        return destination.AsSpan(0, written).ToArray();
    }

    private static byte[] EncodeJpegRgb()
    {
        var rgba = new byte[Width * Height * 4];
        for (var y = 0; y < Height; y++)
        for (var x = 0; x < Width; x++)
        {
            var offset = (y * Width + x) * 4;
            var value = (byte)(20 + x + y * Width);
            rgba[offset] = value;
            rgba[offset + 1] = (byte)(value + 30);
            rgba[offset + 2] = (byte)(value + 60);
            rgba[offset + 3] = 255;
        }

        var destination = new byte[ImageCodec.GetMaxEncodedSize(Width, Height, ImageFormat.Jpeg)];
        Assert.True(ImageCodec.TryEncodeJpeg(rgba, Width, Height, Width * 4, JpegEncodeOptions.Default, destination, out var written, out var error), error.ToString());
        return destination.AsSpan(0, written).ToArray();
    }

    private static byte[] EncodeFloatTiff()
    {
        var rgba = new float[Width * Height * 4];
        for (var i = 0; i < rgba.Length; i++) rgba[i] = (i % 61) / 61f;
        var destination = new byte[ImageCodec.GetMaxEncodedSizeFloat(Width, Height, ImageFormat.Tiff)];
        Assert.True(ImageCodec.TryEncodeFloat(rgba, Width, Height, Width * 4, TiffFloatEncodeOptions.Default, destination, out var written, out var error), error.ToString());
        return destination.AsSpan(0, written).ToArray();
    }

    private static byte[] InsertPngOrientation(byte[] png, int orientation)
    {
        return MetadataSamples.InsertPngChunk(png, "eXIf", MetadataSamples.BuildExifTiff(orientation));
    }

    private static byte[] InsertJpegOrientation(byte[] jpeg, int orientation)
    {
        var payload = new byte[6 + 26];
        "Exif\0\0"u8.CopyTo(payload);
        MetadataSamples.BuildExifTiff(orientation).CopyTo(payload.AsSpan(6));
        return MetadataSamples.InsertJpegApp1(jpeg, "Exif\0\0"u8, payload.AsSpan(6).ToArray());
    }

    private static byte[] BuildPng16Gray()
    {
        var samples = new ushort[Width * Height];
        for (var i = 0; i < samples.Length; i++) samples[i] = (ushort)(i * 4369);
        var rowBytes = Width * 2;
        var raw = new byte[(rowBytes + 1) * Height];
        var offset = 0;
        for (var y = 0; y < Height; y++)
        {
            raw[offset++] = 0;
            for (var x = 0; x < Width; x++)
            {
                var value = samples[y * Width + x];
                raw[offset++] = (byte)(value >> 8);
                raw[offset++] = (byte)value;
            }
        }

        byte[] compressed;
        using (var output = new MemoryStream())
        {
            using (var zlib = new ZLibStream(output, CompressionLevel.Fastest, leaveOpen: true))
            {
                zlib.Write(raw);
            }

            compressed = output.ToArray();
        }

        byte[] skeleton =
        [
            0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
            0x00, 0x00, 0x00, 0x00, 0x49, 0x45, 0x4E, 0x44, 0xAE, 0x42, 0x60, 0x82,
        ];
        var ihdr = new byte[13];
        WriteUInt32Big(ihdr, 0, Width);
        WriteUInt32Big(ihdr, 4, Height);
        ihdr[8] = 16;
        ihdr[9] = 0;
        var png = MetadataSamples.InsertPngChunk(skeleton, "IHDR", ihdr);
        return MetadataSamples.InsertPngChunk(png, "IDAT", compressed);
    }

    private static void WriteUInt32Big(byte[] target, int offset, uint value)
    {
        target[offset] = (byte)(value >> 24);
        target[offset + 1] = (byte)(value >> 16);
        target[offset + 2] = (byte)(value >> 8);
        target[offset + 3] = (byte)value;
    }
}
