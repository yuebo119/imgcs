// V1：以枚举为单一事实源，对 9 格式逐一走「编码 → 检测 → 读头 → 解码」；
//     任一分派漏改或新增格式未接入都会在此变红。
// V2：每格式 × 每选项的上界完备性——产物必须装得进 GetMaxEncodedSize 并成功写出。
//
// 覆盖边界（ADR-009 第 12 节第 2 条）：本文件只用本库编码器产流，验证自洽；
// 外部流与畸形输入由 ExternalCorpusTests 与 RobustnessTests 独立覆盖，两者互不替代。
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Facade")]
public class FacadeContractTests
{
    private const int Width = 32;
    private const int Height = 24;

    /// <summary>纯色源：供有损格式（JPEG）验证链路，纯色块量化误差可忽略。</summary>
    private static byte[] SolidSource()
    {
        var rgba = new byte[Width * Height * 4];
        for (var i = 0; i < rgba.Length; i += 4)
        {
            rgba[i] = 120;
            rgba[i + 1] = 140;
            rgba[i + 2] = 160;
            rgba[i + 3] = 255;
        }

        return rgba;
    }

    /// <summary>8 色图：色数远小于 GIF 的 256 色上限，量化路径可精确复现，便于断言逐字节往返。</summary>
    private static byte[] ColorSource()
    {
        var rgba = new byte[Width * Height * 4];
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                var index = ((x / 4) + (y / 3) * 4) % 8;
                var offset = (y * Width + x) * 4;
                rgba[offset] = (byte)(index * 32);
                rgba[offset + 1] = (byte)(index * 16 + 8);
                rgba[offset + 2] = (byte)(255 - index * 24);
                rgba[offset + 3] = 255;
            }
        }

        return rgba;
    }

    [Fact]
    public void EnumeratedFormats_RoundTripThroughFacade()
    {
        var formats = Enum.GetValues<ImageFormat>().Where(format => format != ImageFormat.Unknown).ToArray();
        Assert.Equal(13, formats.Length);

        foreach (var format in formats)
        {
            // ANI 只解首帧、不提供编码入口（ADR-012 第 6 节），编码往返矩阵把它排除。
            if (format == ImageFormat.Ani)
            {
                continue;
            }

            // EXR 是浮点 HDR 通路，走专用 float API，不走通用 RGBA8 往返。
            if (format == ImageFormat.Exr)
            {
                AssertExrRoundTrip();
                continue;
            }
            // JPEG 是有损格式，硬边界与噪声在 4:2:0 下会放大误差；它改用纯色源，只验证链路通畅
            // （纯色块是 DC-only，量化误差可忽略）。严格质量门槛由 JpegEncodeTests 的质量对等用例承担。
            var source = format == ImageFormat.Jpeg ? SolidSource() : ColorSource();

            var maxSize = ImageCodec.GetMaxEncodedSize(Width, Height, format);
            Assert.True(maxSize > 0, $"{format} 上界为 0");

            var product = new byte[maxSize];
            Assert.True(
                TryEncode(source, format, product, out var written, out var encodeError),
                $"{format} 编码失败：{encodeError}");
            var encoded = product.AsSpan(0, written).ToArray();

            Assert.Equal(format, ImageCodec.DetectFormat(encoded));

            Assert.True(ImageCodec.TryReadInfo(encoded, out var info, out var readError, DecodeOptions.Default), $"{format} 读头失败：{readError}");
            Assert.Equal(format, info.Format);
            Assert.Equal(Width, info.Width);
            Assert.Equal(Height, info.Height);

            Assert.True(ImageCodec.TryDecode(encoded, out var decoded, out var decodedInfo, out var decodeError, DecodeOptions.Default), $"{format} 解码失败：{decodeError}");
            Assert.Equal(format, decodedInfo.Format);
            Assert.Equal(Width * Height * 4, decoded.Length);

            if (format == ImageFormat.Jpeg)
            {
                AssertPlausiblePixels(source, decoded);
            }
            else
            {
                Assert.Equal(source, decoded);
            }
        }
    }

    private static void AssertExrRoundTrip()
    {
        var bytes = ColorSource();
        var source = new float[bytes.Length];
        for (var i = 0; i < source.Length; i++)
        {
            source[i] = bytes[i] / 255f;
        }

        var bound = ImageCodec.GetMaxEncodedSizeFloat(Width, Height, ImageFormat.Exr);
        Assert.True(bound > 0);
        var product = new byte[bound];
        Assert.True(
            ImageCodec.TryEncodeFloat(source, Width, Height, Width * 4, new ExrEncodeOptions { PixelType = ExrPixelType.Float, Compression = ExrCompression.Zips }, product, out var written, out var encodeError),
            $"{ImageFormat.Exr} 编码失败：{encodeError}");
        var encoded = product.AsSpan(0, written).ToArray();

        Assert.Equal(ImageFormat.Exr, ImageCodec.DetectFormat(encoded));
        Assert.True(ImageCodec.TryReadInfo(encoded, out var info, out var readError, DecodeOptions.Default), $"{ImageFormat.Exr} 读头失败：{readError}");
        Assert.Equal(ImageFormat.Exr, info.Format);
        Assert.Equal(Width, info.Width);
        Assert.Equal(Height, info.Height);

        Assert.True(ImageCodec.TryDecodeFloat(encoded, out var decoded, out _, out var decodeError, DecodeOptions.Default), $"{ImageFormat.Exr} 解码失败：{decodeError}");
        Assert.Equal(source, decoded);
    }

    private static bool TryEncode(byte[] source, ImageFormat format, byte[] destination, out int written, out EncodeError error)
    {
        return format switch
        {
            ImageFormat.Jpeg => ImageCodec.TryEncodeJpeg(source, Width, Height, Width * 4, JpegEncodeOptions.Default, destination, out written, out error),
            ImageFormat.Png => ImageCodec.TryEncodePng(source, Width, Height, Width * 4, PngEncodeOptions.Default, destination, out written, out error),
            ImageFormat.Gif => ImageCodec.TryEncodeGif(source, Width, Height, Width * 4, GifEncodeOptions.Default, destination, out written, out error),
            ImageFormat.Bmp => ImageCodec.TryEncodeBmp(source, Width, Height, Width * 4, BmpEncodeOptions.Default, destination, out written, out error),
            ImageFormat.Tiff => ImageCodec.TryEncodeTiff(source, Width, Height, Width * 4, TiffEncodeOptions.Default, destination, out written, out error),
            ImageFormat.Webp => ImageCodec.TryEncodeWebp(source, Width, Height, Width * 4, destination, out written, out error),
            ImageFormat.Qoi => ImageCodec.TryEncodeQoi(source, Width, Height, Width * 4, destination, out written, out error),
            ImageFormat.Tga => ImageCodec.TryEncodeTga(source, Width, Height, Width * 4, TgaEncodeOptions.Default, destination, out written, out error),
            ImageFormat.Pbm => ImageCodec.TryEncodePbm(source, Width, Height, Width * 4, PbmEncodeOptions.Default, destination, out written, out error),
            ImageFormat.Ico => ImageCodec.TryEncodeIco(source, Width, Height, Width * 4, destination, out written, out error),
            ImageFormat.Cur => ImageCodec.TryEncodeCur(source, Width, Height, Width * 4, CurEncodeOptions.Default, destination, out written, out error),
            _ => throw new ArgumentOutOfRangeException(nameof(format)),
        };
    }

    /// <summary>
    /// 有损方向只断言「形状还在」：忽略 alpha 后 PSNR ≥ 30 dB。纯色源是 DC-only，量化误差可忽略；
    /// 严格质量门槛由 JpegEncodeTests 的质量对等用例承担，本文件只验证分派链路通畅。
    /// </summary>
    private static void AssertPlausiblePixels(byte[] source, byte[] decoded)
    {
        Assert.Equal(source.Length, decoded.Length);
        var squaredError = 0.0;
        var counted = 0;
        for (var i = 0; i < source.Length; i++)
        {
            if (i % 4 == 3) continue; // alpha 全不透明，不参与画质

            var difference = source[i] - decoded[i];
            squaredError += difference * difference;
            counted++;
        }

        var mse = squaredError / counted;
        var psnr = mse == 0 ? double.PositiveInfinity : 10 * Math.Log10(255.0 * 255.0 / mse);
        Assert.True(psnr >= 30.0, $"JPEG 往返 PSNR {psnr:F2} dB 低于 30 dB");
    }

    /// <summary>上界完备性矩阵：每格式 × 每选项档位。</summary>
    [Theory]
    [InlineData(JpegSampling.Ycbcr420)]
    [InlineData(JpegSampling.Ycbcr444)]
    [InlineData(JpegSampling.Grayscale)]
    public void JpegOptionVariants_ProductFitsDeclaredBound(JpegSampling sampling)
    {
        var source = ColorSource();
        var options = new JpegEncodeOptions { Sampling = sampling };
        AssertProductFitsDeclaredBound(ImageFormat.Jpeg,
            (byte[] destination, out int written, out EncodeError error) => ImageCodec.TryEncodeJpeg(source, Width, Height, Width * 4, options, destination, out written, out error));
    }

    [Theory]
    [InlineData(PngColorType.Auto)]
    [InlineData(PngColorType.Rgb)]
    [InlineData(PngColorType.Palette)]
    [InlineData(PngColorType.Grayscale)]
    [InlineData(PngColorType.GrayAlpha)]
    [InlineData(PngColorType.Rgba)]
    public void PngOptionVariants_ProductFitsDeclaredBound(PngColorType colorType)
    {
        var source = ColorSource();
        var options = new PngEncodeOptions { ColorType = colorType };
        AssertProductFitsDeclaredBound(ImageFormat.Png,
            (byte[] destination, out int written, out EncodeError error) => ImageCodec.TryEncodePng(source, Width, Height, Width * 4, options, destination, out written, out error));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GifOptionVariants_ProductFitsDeclaredBound(bool transparency)
    {
        var source = ColorSource();
        var options = new GifEncodeOptions { Transparency = transparency };
        AssertProductFitsDeclaredBound(ImageFormat.Gif,
            (byte[] destination, out int written, out EncodeError error) => ImageCodec.TryEncodeGif(source, Width, Height, Width * 4, options, destination, out written, out error));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BmpOptionVariants_ProductFitsDeclaredBound(bool force32Bit)
    {
        var source = ColorSource();
        var options = new BmpEncodeOptions { Force32Bit = force32Bit };
        AssertProductFitsDeclaredBound(ImageFormat.Bmp,
            (byte[] destination, out int written, out EncodeError error) => ImageCodec.TryEncodeBmp(source, Width, Height, Width * 4, options, destination, out written, out error));
    }

    [Theory]
    [InlineData(TiffCompression.None)]
    [InlineData(TiffCompression.Deflate)]
    [InlineData(TiffCompression.Lzw)]
    public void TiffOptionVariants_ProductFitsDeclaredBound(TiffCompression compression)
    {
        var source = ColorSource();
        var options = new TiffEncodeOptions { Compression = compression };
        AssertProductFitsDeclaredBound(ImageFormat.Tiff,
            (byte[] destination, out int written, out EncodeError error) => ImageCodec.TryEncodeTiff(source, Width, Height, Width * 4, options, destination, out written, out error));
    }

    [Fact]
    public void WebpOptionVariants_ProductFitsDeclaredBound()
    {
        var source = ColorSource();
        AssertProductFitsDeclaredBound(ImageFormat.Webp,
            (byte[] destination, out int written, out EncodeError error) => ImageCodec.TryEncodeWebp(source, Width, Height, Width * 4, destination, out written, out error));
    }

    [Fact]
    public void QoiOptionVariants_ProductFitsDeclaredBound()
    {
        var source = ColorSource();
        AssertProductFitsDeclaredBound(ImageFormat.Qoi,
            (byte[] destination, out int written, out EncodeError error) => ImageCodec.TryEncodeQoi(source, Width, Height, Width * 4, destination, out written, out error));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TgaOptionVariants_ProductFitsDeclaredBound(bool useRle)
    {
        var source = ColorSource();
        var options = new TgaEncodeOptions { UseRle = useRle };
        AssertProductFitsDeclaredBound(ImageFormat.Tga,
            (byte[] destination, out int written, out EncodeError error) => ImageCodec.TryEncodeTga(source, Width, Height, Width * 4, options, destination, out written, out error));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PbmOptionVariants_ProductFitsDeclaredBound(bool ascii)
    {
        var source = ColorSource();
        var options = new PbmEncodeOptions { Ascii = ascii };
        AssertProductFitsDeclaredBound(ImageFormat.Pbm,
            (byte[] destination, out int written, out EncodeError error) => ImageCodec.TryEncodePbm(source, Width, Height, Width * 4, options, destination, out written, out error));
    }

    private delegate bool EncodeInto(byte[] destination, out int written, out EncodeError error);

    private static void AssertProductFitsDeclaredBound(ImageFormat format, EncodeInto encode)
    {
        var maxSize = ImageCodec.GetMaxEncodedSize(Width, Height, format);
        Assert.True(maxSize > 0, $"{format} 上界为 0");

        var product = new byte[maxSize];
        Assert.True(encode(product, out var written, out var error), $"{format} 在声明上界内编码失败：{error}");
        Assert.InRange(written, 1, maxSize);

        // 上界是硬承诺：少一个字节必须失败，且回填所需大小不低于实际产物（FR-E-04）。
        var tooSmall = new byte[written - 1];
        Assert.False(encode(tooSmall, out var required, out var smallError));
        Assert.Equal(EncodeError.DestinationTooSmall, smallError);
        Assert.True(required >= written, $"{format} 失败时回填的所需大小 {required} 小于实际产物 {written}");
    }

    [Fact]
    public void Jpeg422_IsExplicitlyUnsupported()
    {
        // format-scope 第 6 节：首版 JPEG 编码只做 4:2:0、4:4:4 与灰度；422 必须显式拒绝而不是静默按 4:2:0 处理。
        var options = new JpegEncodeOptions { Sampling = JpegSampling.Ycbcr422 };
        var product = new byte[ImageCodec.GetMaxEncodedSize(Width, Height, ImageFormat.Jpeg)];
        var source = ColorSource();
        Assert.False(ImageCodec.TryEncodeJpeg(source, Width, Height, Width * 4, options, product, out var written, out var error));
        Assert.Equal(EncodeError.UnsupportedFeature, error);
        Assert.Equal(0, written);
    }

}
