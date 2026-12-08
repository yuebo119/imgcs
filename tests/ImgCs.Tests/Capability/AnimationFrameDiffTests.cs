// IR-08（ADR-035）：三格式动画帧差。无变化与局部变化帧体积显著小于全变；
// 回读逐帧合成与源一致。
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Animation")]
public class AnimationFrameDiffTests
{
    private const int Width = 32;
    private const int Height = 24;

    [Fact]
    public void Gif_UnchangedFrames_ShrinkAndRoundTrip()
    {
        var frames = BuildFrames(unchanged: true);
        var gif = EncodeGif(frames, out var written);
        var allChanged = EncodeGif(BuildFrames(unchanged: false), out var allWritten);

        Assert.True(written < allWritten, $"无变化 {written} B 应小于全变 {allWritten} B");
        AssertRoundTrip(gif.AsSpan(0, written), frames);
    }

    [Fact]
    public void Apng_UnchangedFrames_ShrinkAndRoundTrip()
    {
        var frames = BuildFrames(unchanged: true);
        var png = EncodeApng(frames, out var written);
        var allChanged = EncodeApng(BuildFrames(unchanged: false), out var allWritten);

        Assert.True(written < allWritten, $"无变化 {written} B 应小于全变 {allWritten} B");
        AssertRoundTrip(png.AsSpan(0, written), frames);
    }

    [Fact]
    public void Webp_UnchangedFrames_ShrinkAndRoundTrip()
    {
        var frames = BuildFrames(unchanged: true);
        var webp = EncodeWebp(frames, out var written);
        var allChanged = EncodeWebp(BuildFrames(unchanged: false), out var allWritten);

        Assert.True(written < allWritten, $"无变化 {written} B 应小于全变 {allWritten} B");
        AssertRoundTrip(webp.AsSpan(0, written), frames);
    }

    private static void AssertRoundTrip(ReadOnlySpan<byte> encoded, AnimationFrame[] expected)
    {
        var decoded = new List<AnimationFrame>();
        Assert.True(ImageCodec.TryEnumerateFrames(encoded, decoded, out var canvasInfo, out var error), error.ToString());
        Assert.Equal(expected.Length, decoded.Count);
        Assert.Equal(Width, canvasInfo.Width);
        Assert.Equal(Height, canvasInfo.Height);
        for (var i = 0; i < expected.Length; i++)
        {
            Assert.True(expected[i].Pixels.Span.SequenceEqual(decoded[i].Pixels.Span), $"第 {i} 帧合成像素不一致");
        }
    }

    /// <summary>三帧：帧 0 底图 + 方块；帧 1 与帧 0 相同；帧 2 方块移动 8 像素。</summary>
    private static AnimationFrame[] BuildFrames(bool unchanged)
    {
        var frames = new AnimationFrame[3];
        for (var i = 0; i < frames.Length; i++)
        {
            var pixels = new byte[Width * Height * 4];
            for (var p = 0; p < Width * Height; p++)
            {
                pixels[p * 4] = 30;
                pixels[p * 4 + 1] = 60;
                pixels[p * 4 + 2] = 90;
                pixels[p * 4 + 3] = 255;
            }

            var shift = unchanged ? 0 : i * 8;
            for (var y = 4; y < 12; y++)
            {
                for (var x = 4 + shift; x < 12 + shift && x < Width; x++)
                {
                    var offset = (y * Width + x) * 4;
                    pixels[offset] = 220;
                    pixels[offset + 1] = 40;
                    pixels[offset + 2] = 40;
                }
            }

            frames[i] = new AnimationFrame(pixels, 100, 0, 0, Width, Height);
        }

        return frames;
    }

    private static byte[] EncodeGif(AnimationFrame[] frames, out int written)
    {
        var gif = new byte[ImageCodec.GetMaxEncodedSizeGifFrames(Width, Height, frames.Length)];
        Assert.True(ImageCodec.TryEncodeGifFrames(frames, Width, Height, GifAnimationEncodeOptions.Default, gif, out written, out var error), error.ToString());
        return gif;
    }

    private static byte[] EncodeApng(AnimationFrame[] frames, out int written)
    {
        var png = new byte[ImageCodec.GetMaxEncodedSizePngFrames(Width, Height, frames.Length)];
        Assert.True(ImageCodec.TryEncodePngFrames(frames, Width, Height, ApngEncodeOptions.Default, png, out written, out var error), error.ToString());
        return png;
    }

    private static byte[] EncodeWebp(AnimationFrame[] frames, out int written)
    {
        var webp = new byte[ImageCodec.GetMaxEncodedSizeWebpFrames(Width, Height, frames.Length)];
        var options = new WebpAnimationEncodeOptions { Lossless = true };
        Assert.True(ImageCodec.TryEncodeWebpFrames(frames, Width, Height, options, webp, out written, out var error), error.ToString());
        return webp;
    }
}
