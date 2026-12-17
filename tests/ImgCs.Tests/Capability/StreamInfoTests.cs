// 流式 Identify（ADR-037）：流式读头与完整 TryReadInfo 一致，且大图不整读。
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Stream")]
public class StreamInfoTests
{
    private sealed class CountingStream(Stream inner, bool canSeek = true) : Stream
    {
        public long BytesRead { get; private set; }

        public override bool CanRead => true;
        public override bool CanSeek => canSeek && inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = inner.Read(buffer, offset, count);
            BytesRead += read;
            return read;
        }

        public override int Read(Span<byte> buffer)
        {
            var read = inner.Read(buffer);
            BytesRead += read;
            return read;
        }

        public override int ReadByte()
        {
            var value = inner.ReadByte();
            if (value >= 0) BytesRead++;
            return value;
        }

        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static byte[] EncodeSample(ImageFormat format, TestCorpusProfile profile, int width, int height, ulong seed)
    {
        var rgba = TestCorpus.Build(profile, width, height, seed);
        var buffer = new byte[ImageCodec.GetMaxEncodedSize(width, height, format)];
        int written;
        bool ok;
        switch (format)
        {
            case ImageFormat.Png:
                ok = ImageCodec.TryEncodePng(rgba, width, height, width * 4, PngEncodeOptions.Default, buffer, out written, out _);
                break;
            case ImageFormat.Jpeg:
                ok = ImageCodec.TryEncodeJpeg(rgba, width, height, width * 4, JpegEncodeOptions.Default, buffer, out written, out _);
                break;
            case ImageFormat.Tiff:
                ok = ImageCodec.TryEncodeTiff(rgba, width, height, width * 4, TiffEncodeOptions.Default, buffer, out written, out _);
                break;
            case ImageFormat.Webp:
                ok = ImageCodec.TryEncodeWebp(rgba, width, height, width * 4, buffer, out written, out _);
                break;
            case ImageFormat.Gif:
                ok = ImageCodec.TryEncodeGif(rgba, width, height, width * 4, GifEncodeOptions.Default, buffer, out written, out _);
                break;
            case ImageFormat.Bmp:
                ok = ImageCodec.TryEncodeBmp(rgba, width, height, width * 4, BmpEncodeOptions.Default, buffer, out written, out _);
                break;
            case ImageFormat.Tga:
                ok = ImageCodec.TryEncodeTga(rgba, width, height, width * 4, TgaEncodeOptions.Default, buffer, out written, out _);
                break;
            case ImageFormat.Qoi:
                ok = ImageCodec.TryEncodeQoi(rgba, width, height, width * 4, buffer, out written, out _);
                break;
            case ImageFormat.Pbm:
                ok = ImageCodec.TryEncodePbm(rgba, width, height, width * 4, PbmEncodeOptions.Default, buffer, out written, out _);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(format));
        }

        Assert.True(ok, $"{format} 编码失败");
        return buffer.AsSpan(0, written).ToArray();
    }

    [Fact]
    public void LargeImages_StopEarly_AndMatchTryReadInfo()
    {
        const int width = 128;
        const int height = 128;
        foreach (var format in new[] { ImageFormat.Png, ImageFormat.Jpeg, ImageFormat.Tiff, ImageFormat.Webp })
        {
            var bytes = EncodeSample(format, TestCorpusProfile.WhiteNoise, width, height, 91);
            Assert.True(bytes.Length > 8192, $"{format} 样本过小（{bytes.Length}），无法验证提前停止");
            Assert.True(ImageCodec.TryReadInfo(bytes, out var expected, out var e0), e0.ToString());

            using var counting = new CountingStream(new MemoryStream(bytes));
            Assert.True(ImageCodec.TryReadInfoStream(counting, out var actual, out var error), error.ToString());
            Assert.Equal(expected, actual);
            Assert.True(counting.BytesRead < bytes.Length, $"{format} 流式读头读取了全部 {bytes.Length} 字节");
            if (format != ImageFormat.Webp)
            {
                Assert.True(counting.BytesRead <= 4096, $"{format} 读取 {counting.BytesRead} 字节，超过头部缓冲");
            }
            else
            {
                Assert.True(counting.BytesRead <= 512, $"WebP 读取 {counting.BytesRead} 字节，未跳过像素载荷");
            }
        }
    }

    [Fact]
    public void SmallFormats_MatchTryReadInfo()
    {
        foreach (var format in new[]
                 {
                     ImageFormat.Png, ImageFormat.Jpeg, ImageFormat.Tiff, ImageFormat.Webp,
                     ImageFormat.Gif, ImageFormat.Bmp, ImageFormat.Tga, ImageFormat.Qoi, ImageFormat.Pbm,
                 })
        {
            var bytes = EncodeSample(format, TestCorpusProfile.PhotoLike, 16, 12, 92);
            Assert.True(ImageCodec.TryReadInfo(bytes, out var expected, out var e0), $"{format}: {e0}");
            using var stream = new MemoryStream(bytes);
            Assert.True(ImageCodec.TryReadInfoStream(stream, out var actual, out var error), $"{format}: {error}");
            Assert.Equal(expected, actual);
        }
    }

    [Fact]
    public void AnimatedWebp_StreamMatchesTryReadInfo()
    {
        const int width = 8;
        const int height = 6;
        var pixels = TestCorpus.Build(TestCorpusProfile.Gradient, width, height, 93);
        AnimationFrame[] frames =
        [
            new AnimationFrame(pixels, 100, 0, 0, width, height),
            new AnimationFrame(pixels, 100, 0, 0, width, height),
        ];
        var buffer = new byte[ImageCodec.GetMaxEncodedSizeWebpFrames(width, height, 2)];
        Assert.True(ImageCodec.TryEncodeWebpFrames(frames, width, height, new WebpAnimationEncodeOptions { Lossless = true }, buffer, out var written, out var encodeError), encodeError.ToString());
        var bytes = buffer.AsSpan(0, written).ToArray();

        Assert.True(ImageCodec.TryReadInfo(bytes, out var expected, out var e0), e0.ToString());
        Assert.Equal(2, expected.FrameCount);
        using var counting = new CountingStream(new MemoryStream(bytes));
        Assert.True(ImageCodec.TryReadInfoStream(counting, out var actual, out var error), error.ToString());
        Assert.Equal(expected, actual);
        Assert.True(counting.BytesRead < bytes.Length, "动画 WebP 未跳过 ANMF 载荷");
    }

    [Fact]
    public void NonSeekableStream_Works()
    {
        var bytes = EncodeSample(ImageFormat.Webp, TestCorpusProfile.WhiteNoise, 64, 64, 91);
        Assert.True(ImageCodec.TryReadInfo(bytes, out var expected, out var e0), e0.ToString());

        using var counting = new CountingStream(new MemoryStream(bytes), canSeek: false);
        Assert.True(ImageCodec.TryReadInfoStream(counting, out var actual, out var error), error.ToString());
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Errors_AndLimits()
    {
        using (var empty = new MemoryStream())
        {
            Assert.False(ImageCodec.TryReadInfoStream(empty, out _, out var error));
            Assert.Equal(DecodeError.Truncated, error);
        }

        var invalid = new byte[32];
        using (var stream = new MemoryStream(invalid))
        {
            Assert.False(ImageCodec.TryReadInfoStream(stream, out _, out var error));
            Assert.Equal(DecodeError.InvalidSignature, error);
        }

        var png = EncodeSample(ImageFormat.Png, TestCorpusProfile.WhiteNoise, 64, 64, 91);
        using (var truncated = new MemoryStream(png.AsSpan(0, 20).ToArray()))
        {
            Assert.False(ImageCodec.TryReadInfoStream(truncated, out _, out var error));
            Assert.Equal(DecodeError.Truncated, error);
        }

        using (var stream = new MemoryStream(png))
        {
            var options = new DecodeOptions { MaxInputBytes = 64 };
            Assert.False(ImageCodec.TryReadInfoStream(stream, out _, out var error, options));
            Assert.Equal(DecodeError.DimensionTooLarge, error);
        }

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        using (var stream = new MemoryStream(png))
        {
            var options = new DecodeOptions { CancellationToken = cts.Token };
            Assert.False(ImageCodec.TryReadInfoStream(stream, out _, out var error, options));
            Assert.Equal(DecodeError.Cancelled, error);
        }
    }
}
