// TP15（P2-G07）与 TP16（P2-G10/G12/G13）：警告全路径与 TIFF/文档边角锁定。
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Facade")]
public class Tp15Tp16Tests
{
    [Fact]
    public void EncodeWebpFrames_EarlyFailure_LastEncodeWarningsIsCurrentSlice()
    {
        // 早期参数失败不得返回上一轮残留警告值：入口清零后本轮应为 None。
        var frames = Array.Empty<AnimationFrame>();
        var destination = new byte[64];
        Assert.False(ImageCodec.TryEncodeWebpFrames(frames, 4, 4, WebpAnimationEncodeOptions.Default, destination, out _, out var error));
        Assert.Equal(EncodeError.InvalidArgument, error);
        Assert.Equal(EncodeWarning.None, ImageCodec.LastEncodeWarnings);
    }

    [Fact]
    public void EncodeGifFrames_EarlyFailure_LastEncodeWarningsIsCurrentSlice()
    {
        var frames = Array.Empty<AnimationFrame>();
        var destination = new byte[64];
        Assert.False(ImageCodec.TryEncodeGifFrames(frames, 4, 4, GifAnimationEncodeOptions.Default, destination, out _, out var error));
        Assert.Equal(EncodeError.InvalidArgument, error);
        Assert.Equal(EncodeWarning.None, ImageCodec.LastEncodeWarnings);
    }
}
