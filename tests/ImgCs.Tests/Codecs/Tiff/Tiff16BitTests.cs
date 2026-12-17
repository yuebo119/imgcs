// TIFF 16 位源直出 16 位布局（ADR-037）：Rgba64 / Rgb48 / Gray16、Predictor 2、方向与错误语义。
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Tiff")]
public class Tiff16BitTests
{
    private const int Width = 4;
    private const int Height = 2;

    private static ushort[] BuildRgb16()
    {
        var values = new ushort[Width * Height * 3];
        for (var i = 0; i < values.Length; i++) values[i] = (ushort)(1000 + i * 317);
        return values;
    }

    [Fact]
    public void Rgb16_DecodesToRgba64Rgb48Gray16()
    {
        var values = BuildRgb16();
        var tiff = UInt16TiffWriter.Write(values, Width, Height, samplesPerPixel: 3, photometric: 2);

        Assert.True(ImageCodec.TryDecode(tiff, out var rgba64, out var rgbaInfo, out var e0, new DecodeOptions { PixelFormat = PixelFormat.Rgba64 }), e0.ToString());
        Assert.Equal(16, rgbaInfo.BitsPerChannel);
        Assert.False(rgbaInfo.HasAlpha);
        Assert.Equal(Width * Height * 8, rgba64.Length);
        for (var i = 0; i < Width * Height; i++)
        {
            Assert.Equal(values[i * 3], Read16(rgba64, i * 8));
            Assert.Equal(values[i * 3 + 1], Read16(rgba64, i * 8 + 2));
            Assert.Equal(values[i * 3 + 2], Read16(rgba64, i * 8 + 4));
            Assert.Equal(65535, Read16(rgba64, i * 8 + 6));
        }

        Assert.True(ImageCodec.TryDecode(tiff, out var rgb48, out _, out var e1, new DecodeOptions { PixelFormat = PixelFormat.Rgb48 }), e1.ToString());
        Assert.Equal(Width * Height * 6, rgb48.Length);
        for (var i = 0; i < values.Length; i++) Assert.Equal(values[i], Read16(rgb48, i * 2));

        Assert.True(ImageCodec.TryDecode(tiff, out var gray16, out _, out var e2, new DecodeOptions { PixelFormat = PixelFormat.Gray16 }), e2.ToString());
        Assert.Equal(Width * Height * 2, gray16.Length);
        for (var i = 0; i < Width * Height; i++) Assert.Equal(values[i * 3], Read16(gray16, i * 2));

        var destination = new byte[Width * Height * 8];
        Assert.True(ImageCodec.TryDecodeInto(tiff, destination, Width * 8, out var intoInfo, out var e3, new DecodeOptions { PixelFormat = PixelFormat.Rgba64 }), e3.ToString());
        Assert.Equal(rgbaInfo, intoInfo);
        Assert.Equal(rgba64, destination);

        Assert.False(ImageCodec.TryDecodeInto(tiff, new byte[Width * Height * 8 - 1], Width * 8, out _, out var smallError, new DecodeOptions { PixelFormat = PixelFormat.Rgba64 }));
        Assert.Equal(DecodeError.DestinationTooSmall, smallError);
    }

    [Fact]
    public void Gray16_BlackAndWhiteIsZero_MapCorrectly()
    {
        var values = new ushort[Width * Height];
        for (var i = 0; i < values.Length; i++) values[i] = (ushort)(i * 6553);
        var blackZero = UInt16TiffWriter.Write(values, Width, Height, samplesPerPixel: 1, photometric: 1);

        Assert.True(ImageCodec.TryDecode(blackZero, out var gray, out _, out var e0, new DecodeOptions { PixelFormat = PixelFormat.Gray16 }), e0.ToString());
        for (var i = 0; i < values.Length; i++) Assert.Equal(values[i], Read16(gray, i * 2));

        var whiteZero = UInt16TiffWriter.Write(values, Width, Height, samplesPerPixel: 1, photometric: 0);
        Assert.True(ImageCodec.TryDecode(whiteZero, out var inverted, out _, out var e1, new DecodeOptions { PixelFormat = PixelFormat.Gray16 }), e1.ToString());
        for (var i = 0; i < values.Length; i++) Assert.Equal((ushort)(65535 - values[i]), Read16(inverted, i * 2));

        var grayAlpha = UInt16TiffWriter.Write([1, 100, 2, 200, 3, 300, 4, 400, 5, 500, 6, 600, 7, 700, 8, 800], Width, Height, samplesPerPixel: 2, photometric: 1);
        Assert.True(ImageCodec.TryDecode(grayAlpha, out var rgba, out var info, out var e2, new DecodeOptions { PixelFormat = PixelFormat.Rgba64 }), e2.ToString());
        Assert.True(info.HasAlpha);
        for (var i = 0; i < Width * Height; i++)
        {
            var grayValue = Read16(rgba, i * 8);
            Assert.Equal(grayValue, Read16(rgba, i * 8 + 2));
            Assert.Equal(grayValue, Read16(rgba, i * 8 + 4));
            Assert.Equal((ushort)((i + 1) * 100), Read16(rgba, i * 8 + 6));
        }
    }

    [Fact]
    public void Rgba16_AssociatedAlpha_Unpremultiplies()
    {
        // 4 像素 RGBA；alpha = 32768，颜色值 16384 → 16384*65535/32768 = 32767（整除截断）。
        var values = new ushort[]
        {
            16384, 8192, 4096, 32768,
            32768, 16384, 8192, 32768,
            0, 0, 0, 0,
            65535, 65535, 65535, 65535,
        };
        var associated = UInt16TiffWriter.Write(values, 4, 1, samplesPerPixel: 4, photometric: 2, associatedAlpha: true);
        Assert.True(ImageCodec.TryDecode(associated, out var rgba, out var info, out var error, new DecodeOptions { PixelFormat = PixelFormat.Rgba64 }), error.ToString());
        Assert.True(info.HasAlpha);
        Assert.Equal(32767, Read16(rgba, 0));
        Assert.Equal(16383, Read16(rgba, 2));
        Assert.Equal(8191, Read16(rgba, 4));
        Assert.Equal(32768, Read16(rgba, 6));
        Assert.Equal(65535, Read16(rgba, 8));
        Assert.Equal(32767, Read16(rgba, 10));
        Assert.Equal(16383, Read16(rgba, 12));
        Assert.Equal(32768, Read16(rgba, 14));
        Assert.Equal(0, Read16(rgba, 16));
        Assert.Equal(0, Read16(rgba, 22));
        Assert.Equal(65535, Read16(rgba, 24));
        Assert.Equal(65535, Read16(rgba, 30));

        var unassociated = UInt16TiffWriter.Write([12345, 23456, 34567, 45678], 1, 1, samplesPerPixel: 4, photometric: 2);
        Assert.True(ImageCodec.TryDecode(unassociated, out var plain, out _, out var e1, new DecodeOptions { PixelFormat = PixelFormat.Rgba64 }), e1.ToString());
        Assert.Equal(12345, Read16(plain, 0));
        Assert.Equal(23456, Read16(plain, 2));
        Assert.Equal(34567, Read16(plain, 4));
        Assert.Equal(45678, Read16(plain, 6));
    }

    [Fact]
    public void Predictor2_16Bit_DecodesExact()
    {
        var values = BuildRgb16();
        var tiff = UInt16TiffWriter.Write(values, Width, Height, samplesPerPixel: 3, photometric: 2, predictor2: true);
        Assert.True(ImageCodec.TryDecode(tiff, out var rgb48, out _, out var error, new DecodeOptions { PixelFormat = PixelFormat.Rgb48 }), error.ToString());
        for (var i = 0; i < values.Length; i++) Assert.Equal(values[i], Read16(rgb48, i * 2));
    }

    [Fact]
    public void Orientation6_16Bit_RotatesAndSwapsDimensions()
    {
        var values = BuildRgb16();
        var tiff = UInt16TiffWriter.Write(values, Width, Height, samplesPerPixel: 3, photometric: 2, orientation: 6);
        var options = new DecodeOptions { PixelFormat = PixelFormat.Rgba64, ApplyOrientation = true };

        Assert.True(ImageCodec.TryDecode(tiff, out var pixels, out var info, out var error, options), error.ToString());
        Assert.Equal(Height, info.Width);
        Assert.Equal(Width, info.Height);
        Assert.Equal(6, info.Orientation);
        for (var y = 0; y < info.Height; y++)
        {
            for (var x = 0; x < info.Width; x++)
            {
                var sourceOffset = ((Height - 1 - x) * Width + y) * 3;
                var target = (y * info.Width + x) * 8;
                Assert.Equal(values[sourceOffset], Read16(pixels, target));
                Assert.Equal(values[sourceOffset + 1], Read16(pixels, target + 2));
                Assert.Equal(values[sourceOffset + 2], Read16(pixels, target + 4));
                Assert.Equal(65535, Read16(pixels, target + 6));
            }
        }

        var destination = new byte[info.Width * info.Height * 8];
        Assert.True(ImageCodec.TryDecodeInto(tiff, destination, info.Width * 8, out var intoInfo, out var e1, options), e1.ToString());
        Assert.Equal(info, intoInfo);
        Assert.Equal(pixels, destination);
    }

    [Fact]
    public void PageAndFirstFrame_16Bit_ReturnDirectOutput()
    {
        var values = BuildRgb16();
        var tiff = UInt16TiffWriter.Write(values, Width, Height, samplesPerPixel: 3, photometric: 2, orientation: 6);
        var options = new DecodeOptions { PixelFormat = PixelFormat.Rgba64, ApplyOrientation = true };

        var page = new byte[Height * Width * 8];
        Assert.True(ImageCodec.TryDecodePage(tiff, 0, page, Height * 8, out var pageInfo, out var e0, options), e0.ToString());
        Assert.Equal(Height, pageInfo.Width);
        Assert.Equal(Width, pageInfo.Height);

        Assert.True(ImageCodec.TryDecodeFirstFrame(tiff, out var first, out var firstInfo, out var e1, options), e1.ToString());
        Assert.Equal(pageInfo, firstInfo);
        Assert.Equal(page, first);

        var firstInto = new byte[Height * Width * 8];
        Assert.True(ImageCodec.TryDecodeFirstFrameInto(tiff, firstInto, Height * 8, out var intoInfo, out var e2, options), e2.ToString());
        Assert.Equal(firstInfo, intoInfo);
        Assert.Equal(first, firstInto);
    }

    [Fact]
    public void EightBitTiff_To16BitLayout_StillUpscales()
    {
        // 8 位源请求 16 位布局仍走 v*257 升位（不受 TIFF 16 位直出影响）。
        var rgba = new byte[] { 10, 20, 30, 255, 40, 50, 60, 255, 70, 80, 90, 255, 100, 110, 120, 255 };
        var rgb = new byte[12];
        for (var i = 0; i < 4; i++)
        {
            rgb[i * 3] = rgba[i * 4];
            rgb[i * 3 + 1] = rgba[i * 4 + 1];
            rgb[i * 3 + 2] = rgba[i * 4 + 2];
        }

        var tiff = MultiPageTiffWriter.Write([(rgb, 2, 2)]);
        Assert.True(ImageCodec.TryDecode(tiff, out var pixels, out _, out var error, new DecodeOptions { PixelFormat = PixelFormat.Rgba64 }), error.ToString());
        Assert.Equal(10 * 257, Read16(pixels, 0));
        Assert.Equal(20 * 257, Read16(pixels, 2));
        Assert.Equal(30 * 257, Read16(pixels, 4));
        Assert.Equal(65535, Read16(pixels, 6));
    }

    private static ushort Read16(byte[] data, int offset) => (ushort)(data[offset] | data[offset + 1] << 8);
}
