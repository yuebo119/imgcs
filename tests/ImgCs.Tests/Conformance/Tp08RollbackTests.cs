// TP08（P1-G08）：帧枚举失败回滚契约——中途失败后集合不得残留本轮半成品帧。
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Conformance")]
public class Tp08RollbackTests
{
    [Fact]
    public void Gif_TruncatedSecondFrame_RollsBackAllFrames()
    {
        var encoded = EncodeGifAnimation();
        // 砍掉尾部使第二帧 LZW 不完整：第一帧已 Add，失败时应整体回滚。
        var truncated = encoded.AsSpan(0, encoded.Length - 8).ToArray();
        var frames = new List<AnimationFrame>();
        frames.Add(new AnimationFrame(new byte[] { 1, 2, 3, 4 }.AsMemory(), 0, 0, 0, 1, 1));

        Assert.False(ImageCodec.TryEnumerateFrames(truncated, frames, out _, out var error));
        Assert.NotEqual(DecodeError.None, error);
        Assert.Single(frames);
        Assert.Equal(1, frames[0].Width);
    }

    [Fact]
    public void Gif_ShortInput_RollsBackAllFrames()
    {
        var frames = new List<AnimationFrame>();
        Assert.False(ImageCodec.TryEnumerateFrames([0x47, 0x49, 0x46], frames, out _, out _));
        Assert.Empty(frames);
    }

    private static byte[] EncodeGifAnimation()
    {
        const int width = 8;
        const int height = 8;
        AnimationFrame[] frames =
        [
            new AnimationFrame(Solid(width, height, 200, 30, 30), 100, 0, 0, width, height),
            new AnimationFrame(Solid(width, height, 30, 60, 200), 100, 0, 0, width, height),
        ];
        var bound = ImageCodec.GetMaxEncodedSizeGifFrames(width, height, frames.Length);
        var destination = new byte[bound];
        Assert.True(ImageCodec.TryEncodeGifFrames(frames, width, height, GifAnimationEncodeOptions.Default, destination, out var written, out var error), error.ToString());
        return destination.AsSpan(0, written).ToArray();
    }

    private static byte[] Solid(int width, int height, byte r, byte g, byte b)
    {
        var rgba = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            rgba[i * 4] = r;
            rgba[i * 4 + 1] = g;
            rgba[i * 4 + 2] = b;
            rgba[i * 4 + 3] = 255;
        }

        return rgba;
    }
}
