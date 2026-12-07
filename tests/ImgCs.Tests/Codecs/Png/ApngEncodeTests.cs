using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

/// <summary>APNG 帧序列编码（ADR-031）：回读帧数/延迟/像素、单帧退化、容量上界与确定性。</summary>
[Trait("Category", "Png")]
[Trait("Category", "png")]
[Trait("Category", "Animation")]
public class ApngEncodeTests
{
    private const int Width = 20;
    private const int Height = 10;

    private static byte[] Solid(int width, int height, byte r, byte g, byte b, byte a = 255)
    {
        var rgba = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            rgba[i * 4] = r;
            rgba[i * 4 + 1] = g;
            rgba[i * 4 + 2] = b;
            rgba[i * 4 + 3] = a;
        }

        return rgba;
    }

    private static AnimationFrame[] TwoFrames() =>
    [
        new AnimationFrame(Solid(Width, Height, 255, 0, 0), 100, 0, 0, Width, Height),
        new AnimationFrame(Solid(Width, Height, 0, 255, 0, 120), 40, 0, 0, Width, Height),
    ];

    private static byte[] Encode(AnimationFrame[] frames, ApngEncodeOptions options = default)
    {
        var bound = ImageCodec.GetMaxEncodedSizePngFrames(Width, Height, frames.Length);
        var destination = new byte[bound];
        Assert.True(
            ImageCodec.TryEncodePngFrames(frames, Width, Height, options, destination, out var written, out var error),
            error.ToString());
        return destination.AsSpan(0, written).ToArray();
    }

    [Fact]
    public void TwoFrames_RoundTripByOwnEnumerator()
    {
        var frames = TwoFrames();
        var png = Encode(frames, new ApngEncodeOptions { LoopCount = 0 });

        var readBack = new List<AnimationFrame>();
        Assert.True(ImageCodec.TryEnumerateFrames(png, readBack, out var canvasInfo, out var error), error.ToString());
        Assert.Equal(Width, canvasInfo.Width);
        Assert.Equal(Height, canvasInfo.Height);
        Assert.Equal(2, readBack.Count);
        Assert.Equal(100, readBack[0].DelayMilliseconds);
        Assert.Equal(40, readBack[1].DelayMilliseconds);

        // 整画布、无混合：每帧像素与输入逐字节一致（RGBA8 无损）。
        Assert.True(Oracle.BytesEqual(frames[0].Pixels.Span, readBack[0].Pixels.Span));
        Assert.True(Oracle.BytesEqual(frames[1].Pixels.Span, readBack[1].Pixels.Span));

        Assert.True(ImageCodec.TryReadAnimationInfo(png, out var info, out error), error.ToString());
        Assert.Equal(2, info.FrameCount);
        Assert.Equal(0, info.LoopCount);
    }

    [Fact]
    public void LoopCount_IsWrittenToActl()
    {
        var png = Encode(TwoFrames(), new ApngEncodeOptions { LoopCount = 3 });
        Assert.True(ImageCodec.TryReadAnimationInfo(png, out var info, out var error), error.ToString());
        Assert.Equal(3, info.LoopCount);

        var actl = png.AsSpan().IndexOf("acTL"u8);
        Assert.True(actl > 0);
        // 类型在 actl，载荷从 +4 开始：num_frames 在 +4，num_plays 在 +8。
        Assert.Equal(3u, System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(actl + 8)));
    }

    [Fact]
    public void SingleFrame_IsPlainPngWithoutAnimationChunks()
    {
        var frames = new[] { TwoFrames()[0] };
        var png = Encode(frames);

        Assert.True(png.AsSpan().IndexOf("acTL"u8) < 0);
        Assert.True(png.AsSpan().IndexOf("fcTL"u8) < 0);
        Assert.True(png.AsSpan().IndexOf("fdAT"u8) < 0);

        Assert.True(ImageCodec.TryDecode(png, out var rgba, out var info, out var error), error.ToString());
        Assert.Equal(Width, info.Width);
        Assert.Equal(Height, info.Height);
        Assert.True(Oracle.BytesEqual(frames[0].Pixels.Span, rgba));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(10)]
    [InlineData(100)]
    public void CapacityBound_DoesNotUnderestimate(int frameCount)
    {
        var frame = new AnimationFrame(Solid(4, 4, 10, 20, 30), 10, 0, 0, 4, 4);
        var frames = new AnimationFrame[frameCount];
        Array.Fill(frames, frame);

        var bound = ImageCodec.GetMaxEncodedSizePngFrames(4, 4, frameCount);
        var destination = new byte[bound];
        Assert.True(
            ImageCodec.TryEncodePngFrames(frames, 4, 4, default, destination, out var written, out var error),
            error.ToString());
        Assert.InRange(written, 1, bound);
    }

    [Fact]
    public void CapacityTooSmall_ReturnsRequiredSize()
    {
        var frames = TwoFrames();
        var full = Encode(frames);
        var tooSmall = new byte[full.Length / 2];
        Assert.False(ImageCodec.TryEncodePngFrames(frames, Width, Height, default, tooSmall, out var required, out var error));
        Assert.Equal(EncodeError.DestinationTooSmall, error);
        Assert.Equal(full.Length, required);
    }

    [Fact]
    public void Encode_IsDeterministic()
    {
        var frames = TwoFrames();
        var first = Encode(frames);
        var second = Encode(frames);
        Assert.True(Oracle.BytesEqual(first, second));
    }

    [Fact]
    public void InvalidArguments_ReturnInvalidArgument()
    {
        var destination = new byte[ImageCodec.GetMaxEncodedSizePngFrames(Width, Height, 2)];
        Assert.False(ImageCodec.TryEncodePngFrames([], Width, Height, default, destination, out _, out var emptyError));
        Assert.Equal(EncodeError.InvalidArgument, emptyError);

        var bad = new[] { new AnimationFrame(Solid(1, 1, 0, 0, 0), 0, 0, 0, 1, 1) };
        Assert.False(ImageCodec.TryEncodePngFrames(bad, Width, Height, default, destination, out _, out var sizeError));
        Assert.Equal(EncodeError.InvalidArgument, sizeError);

        Assert.Throws<ArgumentOutOfRangeException>(() => new ApngEncodeOptions { LoopCount = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new ApngEncodeOptions { CompressionLevel = (PngCompressionLevel)99 });
        Assert.Throws<ArgumentOutOfRangeException>(() => ImageCodec.GetMaxEncodedSizePngFrames(Width, Height, 0));
    }
}
