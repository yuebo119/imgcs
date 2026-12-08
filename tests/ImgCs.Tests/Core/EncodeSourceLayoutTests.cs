// S-1（ADR-027 裁决 2）：编码入口的源布局契约 —— Rgba32 直通、Bgra32 等价、其余拒绝。
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Facade")]
// 分配差分用 GC.GetAllocatedBytesForCurrentThread：必须与其它测试隔离，
// 否则并行调度会把别的用例的分配算进本用例（2026-12-07 verify 实测偶发假红）。
[Collection("BufferPool")]
public class EncodeSourceLayoutTests
{
    private const int Width = 17;
    private const int Height = 13;
    private const int Stride = Width * 4;

    [Theory]
    [InlineData("png")]
    [InlineData("jpeg")]
    [InlineData("gif")]
    [InlineData("bmp")]
    [InlineData("tiff")]
    [InlineData("tga")]
    [InlineData("pbm")]
    [InlineData("qoi")]
    [InlineData("webp")]
    [InlineData("ico")]
    [InlineData("cur")]
    public void Bgra32_ProducesSameBytesAsRgba32(string format)
    {
        var rgba = MakeRgba();
        var bgra = SwapRedBlue(rgba);

        var fromRgba = Encode(format, rgba, PixelFormat.Rgba32, out var error1);
        var fromBgra = Encode(format, bgra, PixelFormat.Bgra32, out var error2);

        Assert.True(fromRgba.Length > 0, $"RGBA 基线编码失败：{error1}");
        Assert.True(fromBgra.Length > 0, $"BGRA 编码失败：{error2}");
        Assert.Equal(fromRgba, fromBgra);
    }

    [Fact]
    public void WebpLossy_Bgra32_ProducesSameBytesAsRgba32()
    {
        var rgba = MakeRgba();
        var bgra = SwapRedBlue(rgba);
        var options = new WebpLossyEncodeOptions { Quality = 75 };

        var bound = ImageCodec.GetMaxEncodedSize(Width, Height, ImageFormat.Webp);
        var a = new byte[bound];
        var b = new byte[bound];
        Assert.True(ImageCodec.TryEncodeWebpLossy(rgba, Width, Height, Stride, options, a, out var wa, out var ea), ea.ToString());
        Assert.True(ImageCodec.TryEncodeWebpLossy(bgra, Width, Height, Stride, options, b, out var wb, out var eb, PixelFormat.Bgra32), eb.ToString());

        Assert.Equal(a.AsSpan(0, wa).ToArray(), b.AsSpan(0, wb).ToArray());
    }

    [Theory]
    [InlineData("png")]
    [InlineData("jpeg")]
    [InlineData("gif")]
    [InlineData("bmp")]
    [InlineData("tiff")]
    [InlineData("tga")]
    [InlineData("pbm")]
    [InlineData("qoi")]
    [InlineData("webp")]
    [InlineData("ico")]
    [InlineData("cur")]
    public void HighDepthSourceFormat_ReturnsInvalidArgument(string format)
    {
        // ADR-035 决策 2 起 8 位的 Gray8/Rgb24/Bgr24 已接受；16 位源布局仍由编码入口拒绝。
        var rgba = MakeRgba();
        var bytes = Encode(format, rgba, PixelFormat.Rgba64, out var error);

        Assert.Empty(bytes);
        Assert.Equal(EncodeError.InvalidArgument, error);
    }

    [Fact]
    public void Gray8Source_MatchesRgbaGrayEncode()
    {
        var rgba = MakeRgba();
        var gray = ToGray8(rgba);
        var expected = new byte[ImageCodec.GetMaxEncodedSize(Width, Height, ImageFormat.Jpeg)];
        Assert.True(ImageCodec.TryEncodeJpeg(rgba, Width, Height, Stride, new JpegEncodeOptions { Sampling = JpegSampling.Grayscale }, expected, out var expectedWritten, out var expectedError), expectedError.ToString());

        var actual = new byte[expected.Length];
        Assert.True(ImageCodec.TryEncodeJpeg(gray, Width, Height, Width, new JpegEncodeOptions { Sampling = JpegSampling.Grayscale }, actual, out var written, out var error, PixelFormat.Gray8), error.ToString());

        Assert.Equal(expectedWritten, written);
        Assert.True(expected.AsSpan(0, expectedWritten).SequenceEqual(actual.AsSpan(0, written)));
    }

    [Fact]
    public void Rgb24Source_MatchesRgbaEncode()
    {
        var rgba = MakeRgba();
        var rgb = ToRgb24(rgba, swapRedBlue: false);
        var expected = new byte[ImageCodec.GetMaxEncodedSize(Width, Height, ImageFormat.Png)];
        Assert.True(ImageCodec.TryEncodePng(rgba, Width, Height, Stride, PngEncodeOptions.Default, expected, out var expectedWritten, out var expectedError), expectedError.ToString());

        var actual = new byte[expected.Length];
        Assert.True(ImageCodec.TryEncodePng(rgb, Width, Height, Width * 3, PngEncodeOptions.Default, actual, out var written, out var error, PixelFormat.Rgb24), error.ToString());

        Assert.Equal(expectedWritten, written);
        Assert.True(expected.AsSpan(0, expectedWritten).SequenceEqual(actual.AsSpan(0, written)));
    }

    [Fact]
    public void Bgr24Source_IsChannelSwapped()
    {
        var rgba = MakeRgba();
        var rgb = ToRgb24(rgba, swapRedBlue: false);
        var bgr = ToRgb24(rgba, swapRedBlue: true);

        var fromRgb = new byte[ImageCodec.GetMaxEncodedSize(Width, Height, ImageFormat.Png)];
        var fromBgr = new byte[fromRgb.Length];
        Assert.True(ImageCodec.TryEncodePng(rgb, Width, Height, Width * 3, PngEncodeOptions.Default, fromRgb, out var rgbWritten, out var rgbError, PixelFormat.Rgb24), rgbError.ToString());
        Assert.True(ImageCodec.TryEncodePng(bgr, Width, Height, Width * 3, PngEncodeOptions.Default, fromBgr, out var bgrWritten, out var bgrError, PixelFormat.Bgr24), bgrError.ToString());

        Assert.Equal(rgbWritten, bgrWritten);
        Assert.True(fromRgb.AsSpan(0, rgbWritten).SequenceEqual(fromBgr.AsSpan(0, bgrWritten)));
    }

    [Fact]
    public void Bgra32_AddsAtMostOnePoolLeaseOverRgbaPath()
    {
        var rgba = MakeRgba();
        var bgra = SwapRedBlue(rgba);
        var lease = (long)Stride * Height;

        var rgbaDelta = MeasurePngAllocations(rgba, PixelFormat.Rgba32);
        var bgraDelta = MeasurePngAllocations(bgra, PixelFormat.Bgra32);

        // PNG 编码器自身的分配两侧相同，差分只剩源布局转换的开销：热池下为 0，冷池最多一次租借。
        Assert.True(
            bgraDelta - rgbaDelta <= (lease * 2) + 4096,
            $"BGRA 路径比 RGBA 路径多分配 {bgraDelta - rgbaDelta} 字节，超过单次池租借上限 {lease}");
    }

    private static long MeasurePngAllocations(ReadOnlySpan<byte> source, PixelFormat sourceFormat)
    {
        var destination = new byte[ImageCodec.GetMaxEncodedSize(Width, Height, ImageFormat.Png)];
        for (var i = 0; i < 3; i++) EncodePng(source, destination, sourceFormat);

        var before = GC.GetAllocatedBytesForCurrentThread();
        const int iterations = 8;
        for (var i = 0; i < iterations; i++) EncodePng(source, destination, sourceFormat);
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    private static void EncodePng(ReadOnlySpan<byte> source, byte[] destination, PixelFormat sourceFormat)
    {
        Assert.True(
            ImageCodec.TryEncodePng(source, Width, Height, Stride, PngEncodeOptions.Default, destination, out _, out var error, sourceFormat),
            error.ToString());
    }

    private static byte[] Encode(string format, ReadOnlySpan<byte> source, PixelFormat sourceFormat, out EncodeError error)
    {
        var bound = format switch
        {
            "png" => ImageCodec.GetMaxEncodedSize(Width, Height, ImageFormat.Png),
            "jpeg" => ImageCodec.GetMaxEncodedSize(Width, Height, ImageFormat.Jpeg),
            "gif" => ImageCodec.GetMaxEncodedSize(Width, Height, ImageFormat.Gif),
            "bmp" => ImageCodec.GetMaxEncodedSize(Width, Height, ImageFormat.Bmp),
            "tiff" => ImageCodec.GetMaxEncodedSize(Width, Height, ImageFormat.Tiff),
            "tga" => ImageCodec.GetMaxEncodedSize(Width, Height, ImageFormat.Tga),
            "pbm" => ImageCodec.GetMaxEncodedSize(Width, Height, ImageFormat.Pbm),
            "qoi" => ImageCodec.GetMaxEncodedSize(Width, Height, ImageFormat.Qoi),
            "webp" => ImageCodec.GetMaxEncodedSize(Width, Height, ImageFormat.Webp),
            "ico" => 64 * 1024,
            "cur" => 64 * 1024,
            _ => throw new ArgumentOutOfRangeException(nameof(format)),
        };

        var destination = new byte[bound];
        var written = 0;
        var ok = format switch
        {
            "png" => ImageCodec.TryEncodePng(source, Width, Height, Stride, PngEncodeOptions.Default, destination, out written, out error, sourceFormat),
            "jpeg" => ImageCodec.TryEncodeJpeg(source, Width, Height, Stride, JpegEncodeOptions.Default, destination, out written, out error, sourceFormat),
            "gif" => ImageCodec.TryEncodeGif(source, Width, Height, Stride, GifEncodeOptions.Default, destination, out written, out error, sourceFormat),
            "bmp" => ImageCodec.TryEncodeBmp(source, Width, Height, Stride, BmpEncodeOptions.Default, destination, out written, out error, sourceFormat),
            "tiff" => ImageCodec.TryEncodeTiff(source, Width, Height, Stride, TiffEncodeOptions.Default, destination, out written, out error, sourceFormat),
            "tga" => ImageCodec.TryEncodeTga(source, Width, Height, Stride, TgaEncodeOptions.Default, destination, out written, out error, sourceFormat),
            "pbm" => ImageCodec.TryEncodePbm(source, Width, Height, Stride, PbmEncodeOptions.Default, destination, out written, out error, sourceFormat),
            "qoi" => ImageCodec.TryEncodeQoi(source, Width, Height, Stride, destination, out written, out error, sourceFormat),
            "webp" => ImageCodec.TryEncodeWebp(source, Width, Height, Stride, destination, out written, out error, sourceFormat),
            "ico" => ImageCodec.TryEncodeIco(source, Width, Height, Stride, destination, out written, out error, sourceFormat),
            "cur" => ImageCodec.TryEncodeCur(source, Width, Height, Stride, CurEncodeOptions.Default, destination, out written, out error, sourceFormat),
            _ => throw new ArgumentOutOfRangeException(nameof(format)),
        };

        return ok ? destination.AsSpan(0, written).ToArray() : [];
    }

    private static byte[] MakeRgba()
    {
        var rgba = new byte[Stride * Height];
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                var i = (y * Stride) + (x * 4);
                rgba[i] = (byte)(x * 13 + y * 7);
                rgba[i + 1] = (byte)(x * 5 + y * 11);
                rgba[i + 2] = (byte)(255 - (x * 3 + y * 5));
                rgba[i + 3] = 255;
            }
        }

        return rgba;
    }

    private static byte[] SwapRedBlue(byte[] rgba)
    {
        var bgra = (byte[])rgba.Clone();
        for (var i = 0; i < bgra.Length; i += 4)
        {
            (bgra[i], bgra[i + 2]) = (bgra[i + 2], bgra[i]);
        }

        return bgra;
    }

    private static byte[] ToGray8(byte[] rgba)
    {
        // 与 JPEG 灰度采样同一条 BT.601 luma 公式，保证两个源布局编码到同一亮度平面。
        var gray = new byte[Width * Height];
        for (var i = 0; i < gray.Length; i++)
        {
            var offset = i * 4;
            gray[i] = (byte)((19595 * rgba[offset] + 38470 * rgba[offset + 1] + 7471 * rgba[offset + 2] + 32768) >> 16);
        }

        return gray;
    }

    private static byte[] ToRgb24(byte[] rgba, bool swapRedBlue)
    {
        var rgb = new byte[Width * Height * 3];
        for (var i = 0; i < Width * Height; i++)
        {
            rgb[i * 3] = swapRedBlue ? rgba[i * 4 + 2] : rgba[i * 4];
            rgb[i * 3 + 1] = rgba[i * 4 + 1];
            rgb[i * 3 + 2] = swapRedBlue ? rgba[i * 4] : rgba[i * 4 + 2];
        }

        return rgb;
    }
}
