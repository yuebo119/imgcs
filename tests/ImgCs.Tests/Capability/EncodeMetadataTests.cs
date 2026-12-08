// IR-02（ADR-035）：编码接受元数据并按容器规范写入。
// 回读逐字节相等、ICC 分包、Orientation 归一、CMYK 跳过与默认产物不变。
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Metadata")]
public class EncodeMetadataTests
{
    private const int Width = 8;
    private const int Height = 6;

    [Fact]
    public void Jpeg_WritesIccExifXmpAndReadsBack()
    {
        var icc = IccSample.Build("RGB ", "sRGB IEC61966-2.1");
        var exif = MetadataSamples.BuildExifTiff(6);
        var xmp = "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"></x:xmpmeta>"u8.ToArray();
        var metadata = new ImageMetadata(icc, exif, xmp, 6);
        var options = new JpegEncodeOptions { Metadata = metadata };

        var encoded = EncodeJpeg(options, out var written);

        Assert.True(ImageCodec.TryReadMetadata(encoded.AsMemory(0, written), out var read, out var error), error.ToString());
        Assert.True(read.IccProfile.Span.SequenceEqual(icc));
        Assert.True(read.HasExif);
        Assert.True(read.HasXmp);
        Assert.True(read.Xmp.Span.SequenceEqual(xmp));
        Assert.Equal(1, read.Orientation);
    }

    [Fact]
    public void Jpeg_LargeIcc_SplitsIntoTwoSegments()
    {
        var icc = IccSample.Build("RGB ", "wide gamut", totalLength: 100_000);
        var options = new JpegEncodeOptions { Metadata = new ImageMetadata(icc, default, default, 1) };

        var encoded = EncodeJpeg(options, out var written);
        var span = encoded.AsSpan(0, written);

        var sequences = new List<(int Sequence, int Total, int Length)>();
        for (var i = 2; i + 4 <= span.Length;)
        {
            if (span[i] != 0xFF) { i++; continue; }
            var marker = span[i + 1];
            if (marker is 0xD8 or 0xD9) { i += 2; continue; }
            if (marker is 0x01 or (>= 0xD0 and <= 0xD9)) { i += 2; continue; }
            if (marker == 0xDA) break;

            var length = (span[i + 2] << 8) | span[i + 3];
            if (marker == 0xE2 && length > 16 && span.Slice(i + 4, 12).SequenceEqual("ICC_PROFILE\0"u8))
            {
                sequences.Add((span[i + 16], span[i + 17], length - 2 - 14));
            }

            i += 2 + length;
        }

        Assert.Equal(2, sequences.Count);
        Assert.Equal(1, sequences[0].Sequence);
        Assert.Equal(2, sequences[0].Total);
        Assert.Equal(2, sequences[1].Sequence);
        Assert.Equal(100_000, sequences[0].Length + sequences[1].Length);

        Assert.True(ImageCodec.TryReadMetadata(encoded.AsMemory(0, written), out var read, out var error), error.ToString());
        Assert.True(read.IccProfile.Span.SequenceEqual(icc));
    }

    [Fact]
    public void Png_WritesIccExifXmpAndReadsBack()
    {
        var icc = IccSample.Build("RGB ", "sRGB");
        var exif = MetadataSamples.BuildExifTiff(8);
        var xmp = "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"></x:xmpmeta>"u8.ToArray();
        var options = new PngEncodeOptions { Metadata = new ImageMetadata(icc, exif, xmp, 8) };

        var encoded = EncodePng(options, out var written);

        Assert.True(ImageCodec.TryReadMetadata(encoded.AsMemory(0, written), out var read, out var error), error.ToString());
        Assert.True(read.IccProfile.Span.SequenceEqual(icc));
        Assert.True(read.HasExif);
        Assert.True(read.HasXmp);
        Assert.True(read.Xmp.Span.SequenceEqual(xmp));
        Assert.Equal(1, read.Orientation);
    }

    [Fact]
    public void CmykProfile_IsSkippedWithWarning()
    {
        var icc = IccSample.Build("CMYK", "Coated FOGRA39");
        var options = new PngEncodeOptions { Metadata = new ImageMetadata(icc, default, default, 1) };

        var encoded = EncodePng(options, out var written);

        Assert.True(ImageCodec.TryReadMetadata(encoded.AsMemory(0, written), out var read, out var error), error.ToString());
        Assert.False(read.HasIccProfile);
        Assert.True(ImageCodec.LastEncodeWarnings.HasFlag(EncodeWarning.IccSkippedColorSpace));
    }

    [Theory]
    [InlineData(MetadataPolicy.KeepAll, true)]
    [InlineData(MetadataPolicy.StripLocation, true)]
    [InlineData(MetadataPolicy.StripAll, false)]
    public void Png_PolicyControlsExifPresence(MetadataPolicy policy, bool expectedExif)
    {
        var exif = BuildExifWithGps();
        var options = new PngEncodeOptions
        {
            Metadata = new ImageMetadata(default, exif, default, 1),
            MetadataPolicy = policy,
        };

        var encoded = EncodePng(options, out var written);

        Assert.True(ImageCodec.TryReadMetadata(encoded.AsMemory(0, written), out var read, out var error), error.ToString());
        Assert.Equal(expectedExif, read.HasExif);
        if (policy == MetadataPolicy.StripLocation)
        {
            Assert.True(read.HasExif);
            Assert.True(read.Exif.Length <= exif.Length);
        }
    }

    [Fact]
    public void EmptyMetadata_ProducesByteIdenticalOutput()
    {
        var withDefault = EncodePng(PngEncodeOptions.Default, out var defaultWritten);
        var withEmpty = EncodePng(new PngEncodeOptions { Metadata = ImageMetadata.Empty }, out var emptyWritten);
        Assert.Equal(defaultWritten, emptyWritten);
        Assert.True(withDefault.AsSpan(0, defaultWritten).SequenceEqual(withEmpty.AsSpan(0, emptyWritten)));

        var jpegDefault = EncodeJpeg(JpegEncodeOptions.Default, out var jpegDefaultWritten);
        var jpegEmpty = EncodeJpeg(new JpegEncodeOptions { Metadata = ImageMetadata.Empty }, out var jpegEmptyWritten);
        Assert.Equal(jpegDefaultWritten, jpegEmptyWritten);
        Assert.True(jpegDefault.AsSpan(0, jpegDefaultWritten).SequenceEqual(jpegEmpty.AsSpan(0, jpegEmptyWritten)));
    }

    [Fact]
    public void WebpLossy_WritesVp8xAndMetadata()
    {
        var icc = IccSample.Build("RGB ", "Display P3");
        var exif = MetadataSamples.BuildExifTiff(6);
        var xmp = "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"></x:xmpmeta>"u8.ToArray();
        var options = new WebpLossyEncodeOptions { Metadata = new ImageMetadata(icc, exif, xmp, 6) };

        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, Width, Height, 9);
        var webp = new byte[ImageCodec.GetMaxEncodedSize(Width, Height, ImageFormat.Webp) + 256 * 1024];
        Assert.True(ImageCodec.TryEncodeWebpLossy(rgba, Width, Height, Width * 4, options, webp, out var written, out var error), error.ToString());

        Assert.True(ImageCodec.TryReadMetadata(webp.AsMemory(0, written), out var read, out var readError), readError.ToString());
        Assert.True(read.IccProfile.Span.SequenceEqual(icc));
        Assert.True(read.HasExif);
        Assert.True(read.Xmp.Span.SequenceEqual(xmp));
        Assert.Equal(1, read.Orientation);

        // 容器开头是 VP8X，ICC 与 EXIF 标志已置位。
        Assert.Equal("VP8X"u8.ToArray(), webp.AsSpan(12, 4).ToArray());
        Assert.True((webp[20] & 0x20) != 0);
        Assert.True((webp[20] & 0x08) != 0);
    }

    [Fact]
    public void WebpLossless_WritesMetadataAndKeepsDefaultBytes()
    {
        var icc = IccSample.Build("RGB ", "sRGB");
        var options = new WebpLosslessEncodeOptions { Metadata = new ImageMetadata(icc, default, default, 1) };

        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, Width, Height, 9);
        var withMetadata = new byte[ImageCodec.GetMaxEncodedSize(Width, Height, ImageFormat.Webp) + 256 * 1024];
        Assert.True(ImageCodec.TryEncodeWebpLossless(rgba, Width, Height, Width * 4, options, withMetadata, out var written, out var error), error.ToString());

        Assert.True(ImageCodec.TryReadMetadata(withMetadata.AsMemory(0, written), out var read, out var readError), readError.ToString());
        Assert.True(read.IccProfile.Span.SequenceEqual(icc));

        var plain = new byte[ImageCodec.GetMaxEncodedSize(Width, Height, ImageFormat.Webp)];
        Assert.True(ImageCodec.TryEncodeWebp(rgba, Width, Height, Width * 4, plain, out var plainWritten, out var plainError), plainError.ToString());
        var defaultOptions = new byte[ImageCodec.GetMaxEncodedSize(Width, Height, ImageFormat.Webp)];
        Assert.True(ImageCodec.TryEncodeWebpLossless(rgba, Width, Height, Width * 4, WebpLosslessEncodeOptions.Default, defaultOptions, out var defaultWritten, out var defaultError), defaultError.ToString());
        Assert.Equal(plainWritten, defaultWritten);
        Assert.True(plain.AsSpan(0, plainWritten).SequenceEqual(defaultOptions.AsSpan(0, defaultWritten)));
    }

    [Fact]
    public void AnimationContainers_WriteMetadataOnce()
    {
        var icc = IccSample.Build("RGB ", "sRGB");
        var frames = new[]
        {
            new AnimationFrame(TestCorpus.Build(TestCorpusProfile.Gradient, Width, Height, 1), 100, 0, 0, Width, Height),
            new AnimationFrame(TestCorpus.Build(TestCorpusProfile.Gradient, Width, Height, 2), 100, 0, 0, Width, Height),
        };

        var apng = new byte[ImageCodec.GetMaxEncodedSizePngFrames(Width, Height, frames.Length) + 256 * 1024];
        var apngOptions = new ApngEncodeOptions { Metadata = new ImageMetadata(icc, default, default, 1) };
        Assert.True(ImageCodec.TryEncodePngFrames(frames, Width, Height, apngOptions, apng, out var apngWritten, out var apngError), apngError.ToString());
        Assert.True(ImageCodec.TryReadMetadata(apng.AsMemory(0, apngWritten), out var apngRead, out var apngReadError), apngReadError.ToString());
        Assert.True(apngRead.IccProfile.Span.SequenceEqual(icc));

        var webp = new byte[ImageCodec.GetMaxEncodedSizeWebpFrames(Width, Height, frames.Length) + 256 * 1024];
        var webpOptions = new WebpAnimationEncodeOptions { Metadata = new ImageMetadata(icc, default, default, 1) };
        Assert.True(ImageCodec.TryEncodeWebpFrames(frames, Width, Height, webpOptions, webp, out var webpWritten, out var webpError), webpError.ToString());
        Assert.True(ImageCodec.TryReadMetadata(webp.AsMemory(0, webpWritten), out var webpRead, out var webpReadError), webpReadError.ToString());
        Assert.True(webpRead.IccProfile.Span.SequenceEqual(icc));
    }

    private static byte[] EncodePng(PngEncodeOptions options, out int written)
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, Width, Height, 5);
        var png = new byte[ImageCodec.GetMaxEncodedSize(Width, Height, ImageFormat.Png) + 256 * 1024];
        Assert.True(ImageCodec.TryEncodePng(rgba, Width, Height, Width * 4, options, png, out written, out var error), error.ToString());
        return png;
    }

    private static byte[] EncodeJpeg(JpegEncodeOptions options, out int written)
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, Width, Height, 5);
        var jpeg = new byte[ImageCodec.GetMaxEncodedSize(Width, Height, ImageFormat.Jpeg) + 256 * 1024];
        Assert.True(ImageCodec.TryEncodeJpeg(rgba, Width, Height, Width * 4, options, jpeg, out written, out var error), error.ToString());
        return jpeg;
    }

    /// <summary>IFD0 带 Orientation=6 与 GPS IFD 指针（tag 34853 = 0x10）的最小 TIFF。</summary>
    private static byte[] BuildExifWithGps()
    {
        var buffer = new byte[38]; // 8 头 + 2 条目数 + 2×12 条目 + 4 next-IFD
        buffer[0] = (byte)'I';
        buffer[1] = (byte)'I';
        buffer[2] = 0x2A;
        buffer[4] = 0x08;
        buffer[8] = 0x02; // 两个条目
        buffer[10] = 0x12; // tag 274
        buffer[11] = 0x01;
        buffer[12] = 0x03; // SHORT
        buffer[14] = 0x01;
        buffer[18] = 0x06; // Orientation = 6
        buffer[22] = 0x25; // tag 34853 (0x8825)
        buffer[23] = 0x88;
        buffer[24] = 0x04; // LONG
        buffer[28] = 0x01;
        buffer[34] = 0x10; // GPS IFD 偏移非 0
        return buffer;
    }
}
