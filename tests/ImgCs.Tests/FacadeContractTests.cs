// 门面契约测试（ADR-009 验证体系 V1 与 V2）。
//
// V1：以枚举为单一事实源，对 9 格式逐一走「编码 → 检测 → 读头 → 解码」；
//     门面任一分派漏改、能力表与枚举不一致、或新增格式未接入都会在此变红。
// V2：每格式 × 每选项的上界完备性——产物必须装得进 GetMaxEncodedSize 并成功写出，
//     把「余量充足」从观察变成断言（现状余量 12 倍以上）。
//
// 覆盖边界（ADR-009 第 12 节第 2 条）：本文件只用本库编码器产流，验证自洽；
// 外部流与畸形输入由 ExternalCorpusTests 与 RobustnessTests 独立覆盖，两者互不替代。
using ImgCs.TestKit;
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

    /// <summary>
    /// 无损往返的格式：解码结果必须与输入逐字节一致。
    /// GIF 只在色数 ≤256 时无损，本文件的 8 色源满足该条件（量化路径可精确复现）；
    /// 真实图上的量化损失由 GifTests 覆盖。
    /// </summary>
    private static bool IsLossless(ImageFormat format) => format != ImageFormat.Jpeg;

    [Fact]
    public void EnumeratedFormats_RoundTripThroughFacade()
    {
        var formats = Enum.GetValues<ImageFormat>().Where(format => format != ImageFormat.Unknown).ToArray();
        Assert.Equal(ImageCodec.SupportedFormatCount, formats.Length);

        foreach (var format in formats)
        {
            // JPEG 是有损格式，硬边界与噪声在 4:2:0 下会放大误差；它改用纯色源，只验证链路通畅
            // （纯色块是 DC-only，量化误差可忽略）。严格质量门槛由 JpegEncodeTests 的质量对等用例承担。
            var source = format == ImageFormat.Jpeg ? SolidSource() : ColorSource();

            // 能力表与枚举一致：枚举里出现的格式两个方向都必须声明支持。
            Assert.True(ImageCodec.IsDecodeSupported(format), $"{format} 未声明解码方向");
            Assert.True(ImageCodec.IsEncodeSupported(format), $"{format} 未声明编码方向");
            Assert.NotNull(ImageCodec.GetDefaultOptions(format));

            var maxSize = ImageCodec.GetMaxEncodedSize(Width, Height, format, null);
            Assert.True(maxSize > 0, $"{format} 上界为 0");

            var product = new byte[maxSize];
            Assert.True(
                ImageCodec.TryEncode(source, Width, Height, Width * 4, format, null, product, out var written, out var encodeError),
                $"{format} 编码失败：{encodeError}");
            var encoded = product.AsSpan(0, written).ToArray();

            Assert.Equal(format, ImageCodec.DetectFormat(encoded));

            Assert.True(ImageCodec.TryReadInfo(encoded, out var info, out var readError), $"{format} 读头失败：{readError}");
            Assert.Equal(format, info.Format);
            Assert.Equal(Width, info.Width);
            Assert.Equal(Height, info.Height);

            Assert.True(ImageCodec.TryDecode(encoded, out var decoded, out var decodedInfo, out var decodeError), $"{format} 解码失败：{decodeError}");
            Assert.Equal(format, decodedInfo.Format);
            Assert.Equal(Width * Height * 4, decoded.Length);

            if (IsLossless(format))
            {
                Assert.Equal(source, decoded);
            }
            else
            {
                AssertShapesSource(source, decoded, format);
            }
        }
    }

    /// <summary>
    /// 有损方向只断言「形状还在」：PSNR ≥ 30 dB。8 色硬边界在 4:2:0 下色度会溢出，
    /// 严格质量门槛由 JpegEncodeTests 的质量对等用例承担，本文件只验证分派链路通畅。
    /// </summary>
    private static void AssertShapesSource(byte[] source, byte[] decoded, ImageFormat format)
    {
        var psnr = Psnr(source, decoded, channelsPerPixel: 4);
        Assert.True(psnr >= 30.0, $"{format} 往返 PSNR {psnr:F2} dB 低于 30 dB");
    }

    private static double Psnr(byte[] expected, byte[] actual, int channelsPerPixel)
    {
        Assert.Equal(expected.Length, actual.Length);
        var squaredError = 0.0;
        var counted = 0;
        for (var i = 0; i < expected.Length; i++)
        {
            if (i % channelsPerPixel == 3) continue; // 忽略 alpha：全不透明，不参与画质

            var difference = expected[i] - actual[i];
            squaredError += difference * difference;
            counted++;
        }

        var mse = squaredError / counted;
        return mse == 0 ? double.PositiveInfinity : 10 * Math.Log10(255.0 * 255.0 / mse);
    }

    /// <summary>上界完备性矩阵：每格式 × 每选项档位。</summary>
    public static TheoryData<ImageFormat, EncodeOptions?> OptionVariants() => new()
    {
        { ImageFormat.Jpeg, new JpegEncodeOptions { Sampling = JpegSampling.Ycbcr420 } },
        { ImageFormat.Jpeg, new JpegEncodeOptions { Sampling = JpegSampling.Ycbcr444 } },
        { ImageFormat.Jpeg, new JpegEncodeOptions { Sampling = JpegSampling.Grayscale } },
        { ImageFormat.Jpeg, new JpegEncodeOptions { RestartInterval = 1 } },
        { ImageFormat.Png, new PngEncodeOptions { ColorType = PngColorType.Auto, CompressionLevel = 0 } },
        { ImageFormat.Png, new PngEncodeOptions { ColorType = PngColorType.Rgb, CompressionLevel = 9 } },
        { ImageFormat.Png, new PngEncodeOptions { ColorType = PngColorType.Palette } },
        { ImageFormat.Png, new PngEncodeOptions { ColorType = PngColorType.Grayscale } },
        { ImageFormat.Png, new PngEncodeOptions { ColorType = PngColorType.GrayAlpha } },
        { ImageFormat.Png, new PngEncodeOptions { ColorType = PngColorType.Rgba } },
        { ImageFormat.Gif, new GifEncodeOptions { Transparency = false } },
        { ImageFormat.Gif, new GifEncodeOptions { Transparency = true } },
        { ImageFormat.Bmp, new BmpEncodeOptions { Force32Bit = false } },
        { ImageFormat.Bmp, new BmpEncodeOptions { Force32Bit = true } },
        { ImageFormat.Tiff, new TiffEncodeOptions { UseDeflate = false } },
        { ImageFormat.Tiff, new TiffEncodeOptions { UseDeflate = true, DeflateLevel = 9 } },
        { ImageFormat.Webp, new WebpEncodeOptions { Effort = 0 } },
        { ImageFormat.Webp, new WebpEncodeOptions { Effort = 6 } },
        { ImageFormat.Qoi, new QoiEncodeOptions() },
        { ImageFormat.Tga, new TgaEncodeOptions { UseRle = false } },
        { ImageFormat.Tga, new TgaEncodeOptions { UseRle = true } },
        { ImageFormat.Pbm, new PbmEncodeOptions { Ascii = false } },
        { ImageFormat.Pbm, new PbmEncodeOptions { Ascii = true } },
    };

    [Theory]
    [MemberData(nameof(OptionVariants))]
    public void ProductFitsDeclaredBound(ImageFormat format, EncodeOptions? options)
    {
        var source = ColorSource();
        var maxSize = ImageCodec.GetMaxEncodedSize(Width, Height, format, options);
        Assert.True(maxSize > 0, $"{format} 上界为 0");

        var product = new byte[maxSize];
        Assert.True(
            ImageCodec.TryEncode(source, Width, Height, Width * 4, format, options, product, out var written, out var error),
            $"{format} 在声明上界内编码失败：{error}");
        Assert.InRange(written, 1, maxSize);

        // 上界是硬承诺：少一个字节必须失败，且回填所需大小不低于实际产物（FR-E-04）。
        var tooSmall = new byte[written - 1];
        Assert.False(ImageCodec.TryEncode(source, Width, Height, Width * 4, format, options, tooSmall, out var required, out var smallError));
        Assert.Equal(EncodeError.BufferTooSmall, smallError);
        Assert.True(required >= written, $"{format} 失败时回填的所需大小 {required} 小于实际产物 {written}");
    }

    [Fact]
    public void Jpeg422_IsExplicitlyUnsupported()
    {
        // format-scope 第 6 节：首版 JPEG 编码只做 4:2:0、4:4:4 与灰度；422 必须显式拒绝而不是静默按 4:2:0 处理。
        var options = new JpegEncodeOptions { Sampling = JpegSampling.Ycbcr422 };
        var product = new byte[ImageCodec.GetMaxEncodedSize(Width, Height, ImageFormat.Jpeg, options)];
        var source = ColorSource();
        Assert.False(ImageCodec.TryEncode(source, Width, Height, Width * 4, ImageFormat.Jpeg, options, product, out var written, out var error));
        Assert.Equal(EncodeError.UnsupportedFeature, error);
        Assert.Equal(0, written);
    }

    [Fact]
    public void UnknownFormat_HasNoDefaultsAndNoEncodeSupport()
    {
        Assert.Null(ImageCodec.GetDefaultOptions(ImageFormat.Unknown));
        Assert.False(ImageCodec.IsEncodeSupported(ImageFormat.Unknown));
        Assert.False(ImageCodec.IsDecodeSupported(ImageFormat.Unknown));
    }

    [Fact]
    public void DefaultOptions_MatchOptionTypeDefaults()
    {
        // 默认值单一事实源是选项类型的属性初始值，GetDefaultOptions 只按格式构造。
        var jpeg = Assert.IsType<JpegEncodeOptions>(ImageCodec.GetDefaultOptions(ImageFormat.Jpeg));
        Assert.Equal(JpegSampling.Ycbcr420, jpeg.Sampling);
        Assert.Equal(85, jpeg.Quality);

        var png = Assert.IsType<PngEncodeOptions>(ImageCodec.GetDefaultOptions(ImageFormat.Png));
        Assert.Equal(PngColorType.Auto, png.ColorType);
        Assert.Equal(6, png.CompressionLevel);

        var tiff = Assert.IsType<TiffEncodeOptions>(ImageCodec.GetDefaultOptions(ImageFormat.Tiff));
        Assert.False(tiff.UseDeflate);

        var tga = Assert.IsType<TgaEncodeOptions>(ImageCodec.GetDefaultOptions(ImageFormat.Tga));
        Assert.True(tga.UseRle);

        var pbm = Assert.IsType<PbmEncodeOptions>(ImageCodec.GetDefaultOptions(ImageFormat.Pbm));
        Assert.False(pbm.Ascii);

        Assert.IsType<WebpEncodeOptions>(ImageCodec.GetDefaultOptions(ImageFormat.Webp));
        Assert.IsType<GifEncodeOptions>(ImageCodec.GetDefaultOptions(ImageFormat.Gif));
        Assert.IsType<BmpEncodeOptions>(ImageCodec.GetDefaultOptions(ImageFormat.Bmp));
        Assert.IsType<QoiEncodeOptions>(ImageCodec.GetDefaultOptions(ImageFormat.Qoi));
    }

    [Theory]
    [InlineData(ImageFormat.Png)]
    [InlineData(ImageFormat.Jpeg)]
    [InlineData(ImageFormat.Bmp)]
    public void StreamEntries_MatchSpanEntries(ImageFormat format)
    {
        var source = ColorSource();
        var maxSize = ImageCodec.GetMaxEncodedSize(Width, Height, format, null);
        var spanProduct = new byte[maxSize];
        Assert.True(ImageCodec.TryEncode(source, Width, Height, Width * 4, format, null, spanProduct, out var written, out var encodeError), encodeError.ToString());
        var expected = spanProduct.AsSpan(0, written).ToArray();

        using var output = new MemoryStream();
        Assert.True(ImageCodec.TryEncode(source, Width, Height, Width * 4, format, null, output, out var streamWritten, out var streamEncodeError), streamEncodeError.ToString());
        Assert.Equal(written, streamWritten);
        Assert.Equal(expected, output.ToArray());

        using var input = new MemoryStream(expected);
        Assert.True(ImageCodec.TryDecode(input, out var streamDecoded, out var streamInfo, out var streamDecodeError), streamDecodeError.ToString());
        Assert.True(ImageCodec.TryDecode(expected, out var spanDecoded, out var spanInfo, out var decodeError), decodeError.ToString());
        Assert.Equal(spanInfo, streamInfo);
        Assert.Equal(spanDecoded, streamDecoded);
    }

    [Fact]
    public void StreamDecode_NonSeekableSource_ReadsToEnd()
    {
        var source = ColorSource();
        var maxSize = ImageCodec.GetMaxEncodedSize(Width, Height, ImageFormat.Png, null);
        var product = new byte[maxSize];
        Assert.True(ImageCodec.TryEncode(source, Width, Height, Width * 4, ImageFormat.Png, null, product, out var written, out var encodeError), encodeError.ToString());
        var encoded = product.AsSpan(0, written).ToArray();

        using var inner = new MemoryStream(encoded);
        using var nonSeekable = new NonSeekableReadStream(inner);
        Assert.True(ImageCodec.TryDecode(nonSeekable, out var decoded, out var info, out var error), error.ToString());
        Assert.Equal(ImageFormat.Png, info.Format);
        Assert.Equal(source, decoded);
    }

    [Fact]
    public void StreamEntries_RejectWrongCapability()
    {
        using var nonReadable = new NonReadableStream();
        Assert.Throws<ArgumentException>(() => ImageCodec.TryDecode(nonReadable, out _, out _, out _));

        using var nonWritable = new NonWritableStream();
        Assert.Throws<ArgumentException>(() => ImageCodec.TryEncode([], 1, 1, 4, ImageFormat.Png, null, nonWritable, out _, out _));

        Assert.Throws<ArgumentNullException>(() => ImageCodec.TryDecode((Stream)null!, out _, out _, out _));
        Assert.Throws<ArgumentNullException>(() => ImageCodec.TryEncode([], 1, 1, 4, ImageFormat.Png, null, (Stream)null!, out _, out _));
    }

    private sealed class NonSeekableReadStream(Stream inner) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() => inner.Flush();

        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);

        public override int Read(Span<byte> buffer) => inner.Read(buffer);

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class NonWritableStream : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => 0;

        public override long Position
        {
            get => 0;
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => 0;

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class NonReadableStream : Stream
    {
        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
        }
    }
}
