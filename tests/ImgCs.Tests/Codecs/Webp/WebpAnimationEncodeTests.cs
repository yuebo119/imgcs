using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

/// <summary>动画 WebP 帧序列编码（ADR-031）：回读帧数/延迟/循环/像素、单帧退化、上界与确定性。</summary>
[Trait("Category", "Webp")]
[Trait("Category", "webp")]
[Trait("Category", "Animation")]
public class WebpAnimationEncodeTests
{
    private const int Width = 20;
    private const int Height = 10;

    private static AnimationFrame[] Frames(TestCorpusProfile profile = TestCorpusProfile.PhotoLike) =>
    [
        new AnimationFrame(TestCorpus.Build(profile, Width, Height, 101), 100, 0, 0, Width, Height),
        new AnimationFrame(TestCorpus.Build(profile, Width, Height, 202), 40, 0, 0, Width, Height),
    ];

    private static byte[] Encode(AnimationFrame[] frames, WebpAnimationEncodeOptions options = default)
    {
        var bound = ImageCodec.GetMaxEncodedSizeWebpFrames(Width, Height, frames.Length);
        var destination = new byte[bound];
        Assert.True(
            ImageCodec.TryEncodeWebpFrames(frames, Width, Height, options, destination, out var written, out var error),
            error.ToString());
        return destination.AsSpan(0, written).ToArray();
    }

    [Fact]
    public void Lossless_OddOffsetChange_RoundTripsExactly()
    {
        // 审计修复锁定（2026-12-14）：ANMF x/y 以 2 像素为单位存储。旧写端直写像素值、
        // 读端 *2 解释，奇数 x 的变化矩形会被放大 2 倍而错位。修复后矩形向偶数对齐，
        // 无损档解码须与原帧逐像素一致。
        const int w = 9, h = 4;
        var first = TestCorpus.Build(TestCorpusProfile.PhotoLike, w, h, 7);
        var second = (byte[])first.Clone();
        // 只改 x=3（奇数）起始的 3 列，构造奇数偏移矩形。
        for (var y = 0; y < h; y++)
        {
            for (var x = 3; x < 6; x++)
            {
                var o = (y * w + x) * 4;
                second[o] = 255; second[o + 1] = 0; second[o + 2] = 255; second[o + 3] = 255;
            }
        }

        var frames = new[]
        {
            new AnimationFrame(first, 100, 0, 0, w, h),
            new AnimationFrame(second, 100, 0, 0, w, h),
        };
        var bound = ImageCodec.GetMaxEncodedSizeWebpFrames(w, h, 2);
        var destination = new byte[bound];
        Assert.True(ImageCodec.TryEncodeWebpFrames(frames, w, h, new WebpAnimationEncodeOptions { Lossless = true }, destination, out var written, out var encodeError), encodeError.ToString());

        var readBack = new List<AnimationFrame>();
        Assert.True(ImageCodec.TryEnumerateFrames(destination.AsSpan(0, written), readBack, out _, out var decodeError), decodeError.ToString());
        Assert.Equal(2, readBack.Count);
        Assert.Equal(first, readBack[0].Pixels.ToArray());
        Assert.Equal(second, readBack[1].Pixels.ToArray());
    }

    [Fact]
    public void GetMaxEncodedSize_AtMaxValidDimensions_PositiveAndOversizeThrows()
    {
        // 审计加固（2026-12-14）：上界公式内部改 long 计算防回绕。
        // 10000×10000 为一亿像素上限，是公开入口可达的最大尺寸；超出即抛而非返回负值。
        var bound = ImageCodec.GetMaxEncodedSize(10000, 10000, ImageFormat.Webp);
        Assert.True(bound > 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => ImageCodec.GetMaxEncodedSize(16384, 16384, ImageFormat.Webp));
    }

    [Fact]
    public void Lossy_TwoFrames_RoundTripAndReadAnimationInfo()
    {
        var frames = Frames();
        var webp = Encode(frames, new WebpAnimationEncodeOptions { Quality = 75, LoopCount = 2 });

        var readBack = new List<AnimationFrame>();
        Assert.True(ImageCodec.TryEnumerateFrames(webp, readBack, out var canvasInfo, out var error), error.ToString());
        Assert.Equal(Width, canvasInfo.Width);
        Assert.Equal(Height, canvasInfo.Height);
        Assert.Equal(2, readBack.Count);
        Assert.Equal(100, readBack[0].DelayMilliseconds);
        Assert.Equal(40, readBack[1].DelayMilliseconds);

        var summary0 = Oracle.Compare(frames[0].Pixels.Span, readBack[0].Pixels.Span);
        var summary1 = Oracle.Compare(frames[1].Pixels.Span, readBack[1].Pixels.Span);
        Assert.True(summary0.Psnr >= 20, $"帧 0 PSNR {summary0.Psnr:F2} dB 低于 20 dB");
        Assert.True(summary1.Psnr >= 20, $"帧 1 PSNR {summary1.Psnr:F2} dB 低于 20 dB");

        Assert.True(ImageCodec.TryReadAnimationInfo(webp, out var info, out error), error.ToString());
        Assert.Equal(2, info.FrameCount);
        Assert.Equal(2, info.LoopCount);
    }

    [Fact]
    public void LossyFrame_PsnrIsWithinOneDbOfStaticEncoding()
    {
        // FR-05 判据 2：动画帧复用静态编码器，质量差应只在容器层面，≤1 dB。
        var frames = Frames();
        var animated = Encode(frames, new WebpAnimationEncodeOptions { Quality = 75 });
        var readBack = new List<AnimationFrame>();
        Assert.True(ImageCodec.TryEnumerateFrames(animated, readBack, out _, out var error), error.ToString());
        var animatedPsnr = Oracle.Compare(frames[0].Pixels.Span, readBack[0].Pixels.Span).Psnr;

        var bound = ImageCodec.GetMaxEncodedSize(Width, Height, ImageFormat.Webp);
        var staticWebp = new byte[bound];
        Assert.True(
            ImageCodec.TryEncodeWebpLossy(frames[0].Pixels.Span, Width, Height, Width * 4, new WebpLossyEncodeOptions { Quality = 75 }, staticWebp, out var written, out var staticError),
            staticError.ToString());
        Assert.True(ImageCodec.TryDecode(staticWebp.AsSpan(0, written), out var staticPixels, out _, out var decodeError), decodeError.ToString());
        var staticPsnr = Oracle.Compare(frames[0].Pixels.Span, staticPixels).Psnr;

        Assert.True(Math.Abs(animatedPsnr - staticPsnr) <= 1.0, $"动画帧 {animatedPsnr:F2} dB 与静态 {staticPsnr:F2} dB 差超过 1 dB");
    }

    [Fact]
    public void Lossless_TwoFrames_RoundTripExact()
    {
        var frames = Frames(TestCorpusProfile.Gradient);
        var webp = Encode(frames, new WebpAnimationEncodeOptions { Lossless = true, LoopCount = 0 });

        var readBack = new List<AnimationFrame>();
        Assert.True(ImageCodec.TryEnumerateFrames(webp, readBack, out _, out var error), error.ToString());
        Assert.Equal(2, readBack.Count);
        Assert.True(Oracle.BytesEqual(frames[0].Pixels.Span, readBack[0].Pixels.Span));
        Assert.True(Oracle.BytesEqual(frames[1].Pixels.Span, readBack[1].Pixels.Span));
    }

    [Fact]
    public void Lossy_WithAlpha_RoundTripsAlpha()
    {
        var pixels = TestCorpus.Build(TestCorpusProfile.Gradient, Width, Height, 5);
        for (var i = 3; i < pixels.Length; i += 4) pixels[i] = (byte)(i % 251);
        AnimationFrame[] frames = [new AnimationFrame(pixels, 100, 0, 0, Width, Height)];

        var bound = ImageCodec.GetMaxEncodedSizeWebpFrames(Width, Height, 1);
        var destination = new byte[bound];
        Assert.True(ImageCodec.TryEncodeWebpFrames(frames, Width, Height, new WebpAnimationEncodeOptions { Quality = 80 }, destination, out var written, out var encodeError), encodeError.ToString());

        var readBack = new List<AnimationFrame>();
        Assert.True(ImageCodec.TryEnumerateFrames(destination.AsSpan(0, written), readBack, out _, out var error), error.ToString());
        var decodedAlpha = readBack[0].Pixels.Span;
        for (var i = 3; i < pixels.Length; i += 4)
        {
            Assert.Equal(pixels[i], decodedAlpha[i]);
        }
    }

    [Fact]
    public void SingleFrame_IsStaticWebpWithoutAnimationChunks()
    {
        var frames = new[] { Frames()[0] };
        var webp = Encode(frames);

        Assert.True(webp.AsSpan().IndexOf("ANIM"u8) < 0);
        Assert.True(webp.AsSpan().IndexOf("ANMF"u8) < 0);

        Assert.True(ImageCodec.TryDecode(webp, out var rgba, out var info, out var error), error.ToString());
        Assert.Equal(Width, info.Width);
        Assert.Equal(Height, info.Height);
        Assert.Equal(Width * Height * 4, rgba.Length);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(10, false)]
    [InlineData(5, true)]
    public void CapacityBound_DoesNotUnderestimate(int frameCount, bool lossless)
    {
        var frame = new AnimationFrame(TestCorpus.Build(TestCorpusProfile.Gradient, 4, 4, 9), 10, 0, 0, 4, 4);
        var frames = new AnimationFrame[frameCount];
        Array.Fill(frames, frame);

        var bound = ImageCodec.GetMaxEncodedSizeWebpFrames(4, 4, frameCount);
        var destination = new byte[bound];
        Assert.True(
            ImageCodec.TryEncodeWebpFrames(frames, 4, 4, new WebpAnimationEncodeOptions { Lossless = lossless }, destination, out var written, out var error),
            error.ToString());
        Assert.InRange(written, 1, bound);
    }

    [Fact]
    public void CapacityTooSmall_ReturnsRequiredSize()
    {
        var frames = Frames();
        var full = Encode(frames);
        var tooSmall = new byte[full.Length / 2];
        Assert.False(ImageCodec.TryEncodeWebpFrames(frames, Width, Height, default, tooSmall, out var required, out var error));
        Assert.Equal(EncodeError.DestinationTooSmall, error);
        Assert.Equal(full.Length, required);
    }

    [Fact]
    public void Encode_IsDeterministic()
    {
        var frames = Frames();
        Assert.True(Oracle.BytesEqual(Encode(frames), Encode(frames)));
    }

    [Fact]
    public void InvalidArguments_ReturnInvalidArgument()
    {
        var destination = new byte[ImageCodec.GetMaxEncodedSizeWebpFrames(Width, Height, 2)];
        Assert.False(ImageCodec.TryEncodeWebpFrames([], Width, Height, default, destination, out _, out var emptyError));
        Assert.Equal(EncodeError.InvalidArgument, emptyError);

        var bad = new[] { new AnimationFrame(new byte[4], 0, 0, 0, 1, 1) };
        Assert.False(ImageCodec.TryEncodeWebpFrames(bad, Width, Height, default, destination, out _, out var sizeError));
        Assert.Equal(EncodeError.InvalidArgument, sizeError);

        Assert.Throws<ArgumentOutOfRangeException>(() => new WebpAnimationEncodeOptions { LoopCount = 65536 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new WebpAnimationEncodeOptions { Quality = 101 });
        Assert.Throws<ArgumentOutOfRangeException>(() => ImageCodec.GetMaxEncodedSizeWebpFrames(Width, Height, 0));
    }
}
