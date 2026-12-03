// 流式解码入口（ADR-019 / ADR-021）：与 span 路径逐字节一致，且明示「不保证零分配」。
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Stream")]
public class StreamIoTests
{
    private static byte[] EncodePng(byte[] rgba, int width, int height)
    {
        var png = new byte[ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Png)];
        Assert.True(ImageCodec.TryEncodePng(rgba, width, height, width * 4, PngEncodeOptions.Default, png, out var written, out var error), error.ToString());
        return png.AsSpan(0, written).ToArray();
    }

    [Fact]
    public void DecodeStream_MatchesSpanPath()
    {
        const int width = 24;
        const int height = 16;
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 61);
        var png = EncodePng(rgba, width, height);

        Assert.True(ImageCodec.TryDecode(png, out var expected, out var expectedInfo, out var e1), e1.ToString());

        using var stream = new MemoryStream(png);
        Assert.True(ImageCodec.TryDecodeStream(stream, out var actual, out var actualInfo, out var e2), e2.ToString());

        Assert.Equal(expectedInfo, actualInfo);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void DecodeStream_NonSeekableStream_Works()
    {
        const int width = 16;
        const int height = 16;
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, width, height, 62);
        var png = EncodePng(rgba, width, height);

        Assert.True(ImageCodec.TryDecode(png, out var expected, out _, out _));

        using var stream = new NonSeekableStream(png);
        Assert.True(ImageCodec.TryDecodeStream(stream, out var actual, out _, out var error), error.ToString());
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void DecodeStream_RespectsMaxInputBytes()
    {
        const int width = 16;
        const int height = 16;
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, width, height, 63);
        var png = EncodePng(rgba, width, height);

        using var stream = new MemoryStream(png);
        var options = new DecodeOptions { MaxInputBytes = png.Length - 1 };
        Assert.False(ImageCodec.TryDecodeStream(stream, out _, out _, out var error, options));
        Assert.Equal(DecodeError.DimensionTooLarge, error);
    }

    [Fact]
    public void DecodeStream_EmptyStream_ReturnsTruncated()
    {
        using var stream = new MemoryStream();
        Assert.False(ImageCodec.TryDecodeStream(stream, out _, out _, out var error));
        Assert.Equal(DecodeError.Truncated, error);
    }

    [Fact]
    public void DecodeStream_TruncatedData_ReturnsTruncated()
    {
        const int width = 16;
        const int height = 16;
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, width, height, 64);
        var png = EncodePng(rgba, width, height);

        // 截掉尾部：可 seek 流会按 Length 读满，解码阶段报 Truncated。
        using var stream = new MemoryStream(png.AsSpan(0, png.Length / 2).ToArray());
        Assert.False(ImageCodec.TryDecodeStream(stream, out _, out _, out var error));
        Assert.True(error is DecodeError.Truncated or DecodeError.InvalidData, error.ToString());
    }

    [Fact]
    public void DecodeStream_DoesAllocate()
    {
        // ADR-019 明确：流式入口不保证零分配。此测试锁定该事实，防止有人误以为它满足 NFR-02。
        const int width = 32;
        const int height = 32;
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 65);
        var png = EncodePng(rgba, width, height);

        // 预热
        using (var warmup = new MemoryStream(png))
        {
            ImageCodec.TryDecodeStream(warmup, out _, out _, out _);
        }

        // 计数窗口只含库调用：MemoryStream 构造放在窗口外，否则恒有分配，断言无法证明流入口的行为。
        using var stream = new MemoryStream(png);
        var before = GC.GetAllocatedBytesForCurrentThread();
        ImageCodec.TryDecodeStream(stream, out _, out _, out _);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated > 0, "流式入口应当有分配，若为零说明测量方式有误");
    }

    [Fact]
    public void StreamRoundTrip_PreservesPixels()
    {
        const int width = 18;
        const int height = 14;
        var rgba = TestCorpus.Build(TestCorpusProfile.UiLowEntropy, width, height, 68);

        var png = EncodePng(rgba, width, height);
        using var encoded = new MemoryStream(png);

        Assert.True(ImageCodec.TryDecodeStream(encoded, out var decoded, out var info, out var decodeError), decodeError.ToString());

        Assert.Equal(width, info.Width);
        Assert.Equal(height, info.Height);
        Assert.Equal(rgba, decoded);
    }

    /// <summary>不可 seek 的只读流包装，用于验证块增长路径。</summary>
    private sealed class NonSeekableStream : Stream
    {
        private readonly byte[] _data;
        private int _position;

        public NonSeekableStream(byte[] data) => _data = data;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var available = Math.Min(count, _data.Length - _position);
            if (available <= 0) return 0;
            Array.Copy(_data, _position, buffer, offset, available);
            _position += available;
            return available;
        }

        public override void Flush() { }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
