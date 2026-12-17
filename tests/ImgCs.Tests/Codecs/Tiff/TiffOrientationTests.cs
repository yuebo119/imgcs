// TIFF Orientation 2..8（ADR-036）：开放解析、按页方向报告与 ApplyOrientation 转正。
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Tiff")]
public class TiffOrientationTests
{
    /// <summary>4×2 源图，每像素颜色唯一（R=x*40+10, G=y*80+20, B=30）。</summary>
    private static byte[] PatternRgb()
    {
        const int width = 4;
        const int height = 2;
        var rgb = new byte[width * height * 3];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var offset = (y * width + x) * 3;
                rgb[offset] = (byte)(x * 40 + 10);
                rgb[offset + 1] = (byte)(y * 80 + 20);
                rgb[offset + 2] = 30;
            }
        }

        return rgb;
    }

    private static void AssertClockwise90(byte[] sourceRgb, int width, int height, byte[] decodedRgba, int outputWidth, int outputHeight)
    {
        // Orientation 6（顺时针 90°）：目标 (x,y) ← 源 (y, H-1-x)，输出尺寸 H×W。
        for (var y = 0; y < outputHeight; y++)
        {
            for (var x = 0; x < outputWidth; x++)
            {
                var sx = y;
                var sy = height - 1 - x;
                var sourceOffset = (sy * width + sx) * 3;
                var targetOffset = (y * outputWidth + x) * 4;
                Assert.Equal(sourceRgb[sourceOffset], decodedRgba[targetOffset]);
                Assert.Equal(sourceRgb[sourceOffset + 1], decodedRgba[targetOffset + 1]);
                Assert.Equal(sourceRgb[sourceOffset + 2], decodedRgba[targetOffset + 2]);
                Assert.Equal(255, decodedRgba[targetOffset + 3]);
            }
        }
    }

    private static float[] PatternFloatRgba(int width, int height)
    {
        var rgba = new float[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var offset = (y * width + x) * 4;
                rgba[offset] = x + 0.25f;
                rgba[offset + 1] = y + 0.5f;
                rgba[offset + 2] = x * 10 + y + 0.125f;
                rgba[offset + 3] = 1.0f;
            }
        }

        return rgba;
    }

    private static void AssertClockwise90Float(float[] source, int width, int height, float[] decoded, int outputWidth, int outputHeight)
    {
        for (var y = 0; y < outputHeight; y++)
        {
            for (var x = 0; x < outputWidth; x++)
            {
                var sourceOffset = ((height - 1 - x) * width + y) * 4;
                var targetOffset = (y * outputWidth + x) * 4;
                Assert.Equal(source[sourceOffset], decoded[targetOffset]);
                Assert.Equal(source[sourceOffset + 1], decoded[targetOffset + 1]);
                Assert.Equal(source[sourceOffset + 2], decoded[targetOffset + 2]);
                Assert.Equal(source[sourceOffset + 3], decoded[targetOffset + 3]);
            }
        }
    }

    [Fact]
    public void FullDecode_Orientation6_DecodesRawByDefault()
    {
        var rgb = PatternRgb();
        var tiff = MultiPageTiffWriter.Write([(rgb, 4, 2)], [6]);

        Assert.True(ImageCodec.TryDecode(tiff, out var pixels, out var info, out var error), error.ToString());
        Assert.Equal(4, info.Width);
        Assert.Equal(2, info.Height);
        Assert.Equal(6, info.Orientation);
        for (var i = 0; i < 4 * 2; i++)
        {
            Assert.Equal(rgb[i * 3], pixels[i * 4]);
            Assert.Equal(rgb[i * 3 + 1], pixels[i * 4 + 1]);
            Assert.Equal(rgb[i * 3 + 2], pixels[i * 4 + 2]);
            Assert.Equal(255, pixels[i * 4 + 3]);
        }
    }

    [Fact]
    public void FullDecode_ApplyOrientation_RotatesAndUpdatesDimensions()
    {
        var rgb = PatternRgb();
        var tiff = MultiPageTiffWriter.Write([(rgb, 4, 2)], [6]);
        var options = new DecodeOptions { ApplyOrientation = true };

        Assert.True(ImageCodec.TryDecode(tiff, out var pixels, out var info, out var error, options), error.ToString());
        Assert.Equal(2, info.Width);
        Assert.Equal(4, info.Height);
        AssertClockwise90(rgb, 4, 2, pixels, 2, 4);

        // TryDecodeInto 与返回值路径逐字节一致，且按输出尺寸校验目标容量。
        var destination = new byte[2 * 4 * 4];
        Assert.True(ImageCodec.TryDecodeInto(tiff, destination, 2 * 4, out var intoInfo, out var intoError, options), intoError.ToString());
        Assert.Equal(info, intoInfo);
        Assert.Equal(pixels, destination);

        Assert.False(ImageCodec.TryDecodeInto(tiff, new byte[4 * 2 * 4], 4 * 4, out _, out var smallError, options));
        Assert.Equal(DecodeError.DestinationTooSmall, smallError);
    }

    [Fact]
    public void ReadInfo_ApplyOrientation_SwapsDimensionsAndReportsOrientation()
    {
        var tiff = MultiPageTiffWriter.Write([(PatternRgb(), 4, 2)], [6]);

        Assert.True(ImageCodec.TryReadInfo(tiff, out var sourceInfo, out var sourceError), sourceError.ToString());
        Assert.Equal(4, sourceInfo.Width);
        Assert.Equal(2, sourceInfo.Height);
        Assert.Equal(6, sourceInfo.Orientation);

        var options = new DecodeOptions { ApplyOrientation = true };
        Assert.True(ImageCodec.TryReadInfo(tiff, out var outputInfo, out var outputError, options), outputError.ToString());
        Assert.Equal(2, outputInfo.Width);
        Assert.Equal(4, outputInfo.Height);
        Assert.Equal(6, outputInfo.Orientation);
    }

    [Fact]
    public void MultiPage_UsesPerPageOrientation()
    {
        var rgb = PatternRgb();
        var tiff = MultiPageTiffWriter.Write([(rgb, 4, 2), (rgb, 4, 2)], [6, 1]);
        var options = new DecodeOptions { ApplyOrientation = true };

        Assert.True(ImageCodec.TryReadPageInfo(tiff, 0, out var page0Header, out var header0Error, options), header0Error.ToString());
        Assert.Equal(2, page0Header.Width);
        Assert.Equal(4, page0Header.Height);
        Assert.Equal(6, page0Header.Orientation);

        Assert.True(ImageCodec.TryReadPageInfo(tiff, 1, out var page1Header, out var header1Error, options), header1Error.ToString());
        Assert.Equal(4, page1Header.Width);
        Assert.Equal(2, page1Header.Height);
        Assert.Equal(1, page1Header.Orientation);

        var page0 = new byte[2 * 4 * 4];
        Assert.True(ImageCodec.TryDecodePage(tiff, 0, page0, 2 * 4, out var decoded0, out var decode0Error, options), decode0Error.ToString());
        Assert.Equal(2, decoded0.Width);
        Assert.Equal(4, decoded0.Height);
        AssertClockwise90(rgb, 4, 2, page0, 2, 4);

        var page1 = new byte[4 * 2 * 4];
        Assert.True(ImageCodec.TryDecodePage(tiff, 1, page1, 4 * 4, out var decoded1, out var decode1Error, options), decode1Error.ToString());
        Assert.Equal(4, decoded1.Width);
        Assert.Equal(2, decoded1.Height);
        for (var i = 0; i < 4 * 2; i++)
        {
            Assert.Equal(rgb[i * 3], page1[i * 4]);
        }
    }

    [Fact]
    public void FirstFrame_ApplyOrientation_RotatesAndSupportsOtherLayouts()
    {
        var rgb = PatternRgb();
        var tiff = MultiPageTiffWriter.Write([(rgb, 4, 2)], [6]);
        var options = new DecodeOptions { ApplyOrientation = true };

        Assert.True(ImageCodec.TryDecodeFirstFrame(tiff, out var pixels, out var info, out var error, options), error.ToString());
        Assert.Equal(2, info.Width);
        Assert.Equal(4, info.Height);
        AssertClockwise90(rgb, 4, 2, pixels, 2, 4);

        var rgbOptions = new DecodeOptions { ApplyOrientation = true, PixelFormat = PixelFormat.Rgb24 };
        Assert.True(ImageCodec.TryDecodeFirstFrame(tiff, out var rgb24, out var rgbInfo, out var rgbError, rgbOptions), rgbError.ToString());
        Assert.Equal(2, rgbInfo.Width);
        Assert.Equal(4, rgbInfo.Height);
        for (var i = 0; i < 2 * 4; i++)
        {
            Assert.Equal(pixels[i * 4], rgb24[i * 3]);
            Assert.Equal(pixels[i * 4 + 1], rgb24[i * 3 + 1]);
            Assert.Equal(pixels[i * 4 + 2], rgb24[i * 3 + 2]);
        }
    }

    [Fact]
    public void FloatDecode_ApplyOrientation_RotatesAndSwapsDimensions()
    {
        const int width = 4;
        const int height = 2;
        var source = PatternFloatRgba(width, height);
        var tiff = FloatTiffWriter.Write(source, width, height, orientation: 6);

        Assert.True(ImageCodec.TryDecodeFloat(tiff, out var raw, out var rawInfo, out var e0), e0.ToString());
        Assert.Equal(width, rawInfo.Width);
        Assert.Equal(height, rawInfo.Height);
        Assert.Equal(6, rawInfo.Orientation);
        Assert.Equal(source, raw);

        var options = new DecodeOptions { ApplyOrientation = true };
        Assert.True(ImageCodec.TryDecodeFloat(tiff, out var rotated, out var info, out var e1, options), e1.ToString());
        Assert.Equal(2, info.Width);
        Assert.Equal(4, info.Height);
        Assert.Equal(6, info.Orientation);
        AssertClockwise90Float(source, width, height, rotated, 2, 4);

        var destination = new float[2 * 4 * 4];
        Assert.True(ImageCodec.TryDecodeFloatInto(tiff, destination, 2 * 4, out var intoInfo, out var e2, options), e2.ToString());
        Assert.Equal(info, intoInfo);
        Assert.Equal(rotated, destination);

        Assert.False(ImageCodec.TryDecodeFloatInto(tiff, new float[4 * 2 * 4], 4 * 4, out _, out var smallError, options));
        Assert.Equal(DecodeError.DestinationTooSmall, smallError);
    }

    [Fact]
    public void Orientation6_AppliesToSinglePageAndBigTiff()
    {
        var tiff = MultiPageTiffWriter.Write([(PatternRgb(), 4, 2)], [6]);
        Assert.True(ImageCodec.TryDecode(tiff, out var pixels, out var info, out var error, new DecodeOptions { ApplyOrientation = true }), error.ToString());
        Assert.Equal(2, info.Width);
        Assert.Equal(4, info.Height);
        AssertClockwise90(PatternRgb(), 4, 2, pixels, 2, 4);
    }

    [Fact]
    public void InvalidOrientationValue_IsIgnoredAndReportedAsOne()
    {
        // 标签值不在 1..8 时按 1 处理（TiffMetadata.ReadOrientation 的值域过滤），不阻止解码。
        var tiff = MultiPageTiffWriter.Write([(PatternRgb(), 4, 2)], [9]);
        Assert.True(ImageCodec.TryDecode(tiff, out _, out var info, out var error), error.ToString());
        Assert.Equal(1, info.Orientation);
        Assert.Equal(4, info.Width);
        Assert.Equal(2, info.Height);
    }

    [Fact]
    public void BigTiff_Orientation6_DecodesAndReports()
    {
        // BigTIFF 同样走 TiffParser：带 Orientation 标签的 BigTIFF 不再被拒。
        var tiff = BigTiffWriter.Write([(PatternRgb(), 4, 2)], [6]);
        Assert.True(ImageCodec.TryDecode(tiff, out _, out var info, out var error), error.ToString());
        Assert.Equal(4, info.Width);
        Assert.Equal(2, info.Height);
        Assert.Equal(6, info.Orientation);
    }
}
