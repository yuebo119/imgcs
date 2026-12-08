// IR-03（ADR-035）：一次 TryReadInfo 返回完整头信息。
// 与 TryReadMetadata / TryReadAnimationInfo 逐字段对齐；灰度、无损与帧数按格式声明判定。
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Metadata")]
public class ImageInfoFieldsTests
{
    [Fact]
    public void GrayJpeg_ReportsGrayscaleAndLossy()
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, 8, 8, 3);
        var jpeg = new byte[ImageCodec.GetMaxEncodedSize(8, 8, ImageFormat.Jpeg)];
        var options = new JpegEncodeOptions { Sampling = JpegSampling.Grayscale };
        Assert.True(ImageCodec.TryEncodeJpeg(rgba, 8, 8, 32, options, jpeg, out var written, out var error), error.ToString());

        Assert.True(ImageCodec.TryReadInfo(jpeg.AsSpan(0, written), out var info, out var readError), readError.ToString());
        Assert.True(info.IsGrayscale);
        Assert.False(info.IsLossless);
        Assert.Equal(1, info.FrameCount);
    }

    [Fact]
    public void GrayPng_ReportsGrayscaleAndLossless()
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, 8, 8, 3);
        var png = new byte[ImageCodec.GetMaxEncodedSize(8, 8, ImageFormat.Png)];
        var options = new PngEncodeOptions { ColorType = PngColorType.Grayscale };
        Assert.True(ImageCodec.TryEncodePng(rgba, 8, 8, 32, options, png, out var written, out var error), error.ToString());

        Assert.True(ImageCodec.TryReadInfo(png.AsSpan(0, written), out var info, out var readError), readError.ToString());
        Assert.True(info.IsGrayscale);
        Assert.True(info.IsLossless);
    }

    [Theory]
    [InlineData(ImageFormat.Png)]
    [InlineData(ImageFormat.Gif)]
    [InlineData(ImageFormat.Bmp)]
    [InlineData(ImageFormat.Qoi)]
    [InlineData(ImageFormat.Tga)]
    [InlineData(ImageFormat.Pbm)]
    public void StaticLosslessFormats_ReportLossless(ImageFormat format)
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, 8, 8, 3);
        var encoded = new byte[ImageCodec.GetMaxEncodedSize(8, 8, format)];
        Assert.True(TryEncode(format, rgba, encoded, out var written), format.ToString());

        Assert.True(ImageCodec.TryReadInfo(encoded.AsSpan(0, written), out var info, out var error), error.ToString());
        Assert.True(info.IsLossless);
        Assert.Equal(1, info.FrameCount);
    }

    [Fact]
    public void WebpLosslessAndLossy_ReportIsLosslessByBitstream()
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, 8, 8, 3);

        var lossless = new byte[ImageCodec.GetMaxEncodedSize(8, 8, ImageFormat.Webp)];
        Assert.True(ImageCodec.TryEncodeWebp(rgba, 8, 8, 32, lossless, out var losslessWritten, out var losslessError), losslessError.ToString());
        Assert.True(ImageCodec.TryReadInfo(lossless.AsSpan(0, losslessWritten), out var losslessInfo, out var losslessReadError), losslessReadError.ToString());
        Assert.True(losslessInfo.IsLossless);

        var lossy = new byte[ImageCodec.GetMaxEncodedSize(8, 8, ImageFormat.Webp)];
        Assert.True(ImageCodec.TryEncodeWebpLossy(rgba, 8, 8, 32, WebpLossyEncodeOptions.Default, lossy, out var lossyWritten, out var lossyError), lossyError.ToString());
        Assert.True(ImageCodec.TryReadInfo(lossy.AsSpan(0, lossyWritten), out var lossyInfo, out var lossyReadError), lossyReadError.ToString());
        Assert.False(lossyInfo.IsLossless);
    }

    [Fact]
    public void Png_MetadataFieldsMatchMetadataEntry()
    {
        var png = MetadataSamples.InsertPngChunk(EncodePng(), "eXIf", MetadataSamples.BuildExifTiff(6));
        png = MetadataSamples.InsertPngChunk(png, "iCCP", BuildSrgbIccp());

        Assert.True(ImageCodec.TryReadInfo(png, out var info, out var error), error.ToString());
        Assert.True(ImageCodec.TryReadMetadata(png, out var metadata, out var metadataError), metadataError.ToString());

        Assert.Equal(metadata.Orientation, (int)info.Orientation);
        Assert.Equal(metadata.HasIccProfile, info.HasIccProfile);
        Assert.True(info.HasIccProfile);
    }

    [Fact]
    public void Webp_MetadataFieldsMatchMetadataEntry()
    {
        var webp = MetadataSamples.InsertWebpExif(EncodeWebp(), 8);

        Assert.True(ImageCodec.TryReadInfo(webp, out var info, out var error), error.ToString());
        Assert.True(ImageCodec.TryReadMetadata(webp, out var metadata, out var metadataError), metadataError.ToString());

        Assert.Equal(metadata.Orientation, (int)info.Orientation);
        Assert.Equal(metadata.HasIccProfile, info.HasIccProfile);
    }

    [Fact]
    public void GifAnimation_FrameCountMatchesAnimationInfo()
    {
        var frames = BuildFrames(8, 6, 3);
        var gif = new byte[ImageCodec.GetMaxEncodedSizeGifFrames(8, 6, frames.Length)];
        Assert.True(ImageCodec.TryEncodeGifFrames(frames, 8, 6, GifAnimationEncodeOptions.Default, gif, out var written, out var error), error.ToString());

        AssertFrameCount(gif.AsSpan(0, written), 3);
    }

    [Fact]
    public void Apng_FrameCountMatchesAnimationInfo()
    {
        var frames = BuildFrames(8, 6, 2);
        var png = new byte[ImageCodec.GetMaxEncodedSizePngFrames(8, 6, frames.Length)];
        Assert.True(ImageCodec.TryEncodePngFrames(frames, 8, 6, ApngEncodeOptions.Default, png, out var written, out var error), error.ToString());

        AssertFrameCount(png.AsSpan(0, written), 2);
    }

    [Fact]
    public void StaticGif_FrameCountIsOne()
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, 8, 6, 3);
        var gif = new byte[ImageCodec.GetMaxEncodedSize(8, 6, ImageFormat.Gif)];
        Assert.True(ImageCodec.TryEncodeGif(rgba, 8, 6, 32, GifEncodeOptions.Default, gif, out var written, out var error), error.ToString());

        AssertFrameCount(gif.AsSpan(0, written), 1);
    }

    private static void AssertFrameCount(ReadOnlySpan<byte> encoded, int expected)
    {
        Assert.True(ImageCodec.TryReadInfo(encoded, out var info, out var error), error.ToString());
        Assert.Equal(expected, info.FrameCount);

        Assert.True(ImageCodec.TryReadAnimationInfo(encoded, out var animation, out var animationError), animationError.ToString());
        Assert.Equal(animation.FrameCount, info.FrameCount);
    }

    private static AnimationFrame[] BuildFrames(int width, int height, int count)
    {
        var frames = new AnimationFrame[count];
        for (var i = 0; i < count; i++)
        {
            var pixels = TestCorpus.Build(TestCorpusProfile.Gradient, width, height, (ulong)i);
            frames[i] = new AnimationFrame(pixels, delayMilliseconds: 100, left: 0, top: 0, width, height);
        }

        return frames;
    }

    private static bool TryEncode(ImageFormat format, byte[] rgba, byte[] destination, out int written)
    {
        written = 0;
        return format switch
        {
            ImageFormat.Png => ImageCodec.TryEncodePng(rgba, 8, 8, 32, PngEncodeOptions.Default, destination, out written, out _),
            ImageFormat.Gif => ImageCodec.TryEncodeGif(rgba, 8, 8, 32, GifEncodeOptions.Default, destination, out written, out _),
            ImageFormat.Bmp => ImageCodec.TryEncodeBmp(rgba, 8, 8, 32, BmpEncodeOptions.Default, destination, out written, out _),
            ImageFormat.Qoi => ImageCodec.TryEncodeQoi(rgba, 8, 8, 32, destination, out written, out _),
            ImageFormat.Tga => ImageCodec.TryEncodeTga(rgba, 8, 8, 32, TgaEncodeOptions.Default, destination, out written, out _),
            ImageFormat.Pbm => ImageCodec.TryEncodePbm(rgba, 8, 8, 32, PbmEncodeOptions.Default, destination, out written, out _),
            _ => false,
        };
    }

    private static byte[] EncodePng()
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, 8, 6, 3);
        var png = new byte[ImageCodec.GetMaxEncodedSize(8, 6, ImageFormat.Png)];
        Assert.True(ImageCodec.TryEncodePng(rgba, 8, 6, 32, PngEncodeOptions.Default, png, out var written, out var error), error.ToString());
        return png.AsSpan(0, written).ToArray();
    }

    private static byte[] EncodeWebp()
    {
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, 8, 6, 3);
        var webp = new byte[ImageCodec.GetMaxEncodedSize(8, 6, ImageFormat.Webp)];
        Assert.True(ImageCodec.TryEncodeWebp(rgba, 8, 6, 32, webp, out var written, out var error), error.ToString());
        return webp.AsSpan(0, written).ToArray();
    }

    /// <summary>iCCP 载荷：profile 名 + 0 + 压缩方法 0 + zlib 压缩的最小 sRGB header。</summary>
    private static byte[] BuildSrgbIccp()
    {
        var header = new byte[132];
        header[8] = 0x04; // version 4.3
        header[12] = (byte)'m'; // device class 'mntr'
        header[13] = (byte)'n';
        header[14] = (byte)'t';
        header[15] = (byte)'r';
        header[16] = (byte)'R'; // color space 'RGB '
        header[17] = (byte)'G';
        header[18] = (byte)'B';
        header[19] = (byte)' ';
        header[20] = (byte)'X'; // PCS 'XYZ '
        header[21] = (byte)'Y';
        header[22] = (byte)'Z';
        header[23] = (byte)' ';
        header[36] = (byte)'a'; // signature 'acsp'
        header[37] = (byte)'c';
        header[38] = (byte)'s';
        header[39] = (byte)'p';
        WriteBigEndian(header, 128, 132);

        using var output = new MemoryStream();
        using (var zlib = new System.IO.Compression.ZLibStream(output, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
        {
            zlib.Write(header);
        }

        var payload = new byte["sRGB"u8.Length + 2 + (int)output.Length];
        "sRGB"u8.CopyTo(payload);
        payload[4] = 0; // 名终止
        payload[5] = 0; // 压缩方法 zlib
        output.ToArray().CopyTo(payload.AsSpan(6));
        return payload;
    }

    private static void WriteBigEndian(byte[] target, int offset, int value)
    {
        target[offset] = (byte)(value >> 24);
        target[offset + 1] = (byte)(value >> 16);
        target[offset + 2] = (byte)(value >> 8);
        target[offset + 3] = (byte)value;
    }
}
