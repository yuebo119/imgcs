// GIF 动画编码（ADR-030）：本库编码多帧 → 本库帧枚举 / 参考解码器读回；
// 循环扩展、延迟、透明、容量回填、参数校验与确定性。
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Gif")]
[Trait("Category", "gif")]
[Trait("Category", "Animation")]
public class GifAnimationEncodeTests
{
    private const int Width = 16;
    private const int Height = 12;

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

    private static AnimationFrame[] TwoSolidFrames(int delayFirstMs = 100, int delaySecondMs = 200) =>
    [
        new AnimationFrame(Solid(Width, Height, 230, 20, 20), delayFirstMs, 0, 0, Width, Height),
        new AnimationFrame(Solid(Width, Height, 20, 40, 220), delaySecondMs, 0, 0, Width, Height),
    ];

    private static byte[] Encode(AnimationFrame[] frames, GifAnimationEncodeOptions options = default)
    {
        var bound = ImageCodec.GetMaxEncodedSizeGifFrames(Width, Height, frames.Length);
        var destination = new byte[bound];
        Assert.True(
            ImageCodec.TryEncodeGifFrames(frames, Width, Height, options, destination, out var written, out var error),
            error.ToString());
        return destination.AsSpan(0, written).ToArray();
    }

    private static void AssertFrameColor(AnimationFrame frame, byte r, byte g, byte b)
    {
        var pixels = frame.Pixels.Span;
        // 纯色帧量化应精确；取左上与中心两点。
        foreach (var offset in new[] { 0, (Height / 2 * Width + Width / 2) * 4 })
        {
            Assert.Equal(r, pixels[offset]);
            Assert.Equal(g, pixels[offset + 1]);
            Assert.Equal(b, pixels[offset + 2]);
            Assert.Equal(255, pixels[offset + 3]);
        }
    }

    [Fact]
    public void RoundTrip_TwoFrames_OursToOurs()
    {
        var encoded = Encode(TwoSolidFrames());

        var frames = new List<AnimationFrame>();
        Assert.True(
            ImageCodec.TryEnumerateFrames(encoded, frames, out var canvasInfo, out var error, DecodeOptions.Default),
            error.ToString());

        Assert.Equal(ImageFormat.Gif, canvasInfo.Format);
        Assert.Equal(Width, canvasInfo.Width);
        Assert.Equal(Height, canvasInfo.Height);
        Assert.Equal(2, frames.Count);
        Assert.Equal(100, frames[0].DelayMilliseconds);
        Assert.Equal(200, frames[1].DelayMilliseconds);
        AssertFrameColor(frames[0], 230, 20, 20);
        AssertFrameColor(frames[1], 20, 40, 220);
    }

    [Fact]
    public void RoundTrip_RedThenTransparent_PixelsMatch()
    {
        // TP05/P0-G05：像素由不透明变透明时，严格解码器下不得透出上一帧旧色。
        // 全透明帧走量化器快路径时 usedColors=0，透明索引与本帧 GCE 声明脱钩的历史缺陷
        // 已随本批修复（见 Quantizer 快路径回填）；此处锁定参考解码器第二帧全透明。
        AnimationFrame[] frames =
        [
            new AnimationFrame(Solid(Width, Height, 230, 20, 20), 100, 0, 0, Width, Height),
            new AnimationFrame(Solid(Width, Height, 0, 0, 0, 0), 200, 0, 0, Width, Height),
        ];
        var encoded = Encode(frames);

        using (var image = Image.Load<Rgba32>(encoded))
        {
            Assert.Equal(2, image.Frames.Count);
            using var second = image.Frames.CloneFrame(1);
            var pixels = new byte[Width * Height * 4];
            second.CopyPixelDataTo(pixels);
            Assert.Equal(0, pixels[3]);
        }

        var decoded = new List<AnimationFrame>();
        Assert.True(ImageCodec.TryEnumerateFrames(encoded, decoded, out _, out var error, DecodeOptions.Default), error.ToString());
        Assert.Equal(2, decoded.Count);
        AssertFrameColor(decoded[0], 230, 20, 20);
    }

    [Fact]
    public void RoundTrip_SharedPixelBuffer_SecondFrameNotFrozen()
    {
        // TP05/P0-G05：两帧共享同一数组且内容已改为第二帧时，编码器逐帧读取的是同一内容，
        // 帧差为零、第二帧走 1x1 占位是预期行为（输入本身无变化）。
        // 本用例锁定快照不污染：原地改数组后再编码，两次产物只应反映输入内容变化，
        // 解码第二帧颜色与编码时数组内容一致。
        var shared = Solid(Width, Height, 230, 20, 20);
        AnimationFrame[] frames =
        [
            new AnimationFrame(shared.AsMemory(), 100, 0, 0, Width, Height),
            new AnimationFrame(shared.AsMemory(), 200, 0, 0, Width, Height),
        ];
        for (var i = 0; i < Width * Height; i++)
        {
            shared[i * 4] = 20;
            shared[i * 4 + 1] = 40;
            shared[i * 4 + 2] = 220;
        }

        var encoded = Encode(frames);
        var decoded = new List<AnimationFrame>();
        Assert.True(ImageCodec.TryEnumerateFrames(encoded, decoded, out _, out var error, DecodeOptions.Default), error.ToString());
        Assert.Equal(2, decoded.Count);
        AssertFrameColor(decoded[0], 20, 40, 220);
        AssertFrameColor(decoded[1], 20, 40, 220);
    }

    [Fact]
    public void EncodedAnimation_IsReadableByReferenceDecoder()
    {
        var encoded = Encode(TwoSolidFrames());

        using var image = Image.Load<Rgba32>(encoded);
        Assert.Equal(Width, image.Width);
        Assert.Equal(Height, image.Height);
        Assert.Equal(2, image.Frames.Count);

        var expected = new[] { (230, 20, 20), (20, 40, 220) };
        for (var i = 0; i < 2; i++)
        {
            using var frame = image.Frames.CloneFrame(i);
            var pixels = new byte[Width * Height * 4];
            frame.CopyPixelDataTo(pixels);
            Assert.Equal(expected[i].Item1, pixels[0]);
            Assert.Equal(expected[i].Item2, pixels[1]);
            Assert.Equal(expected[i].Item3, pixels[2]);
        }
    }

    [Fact]
    public void LoopCount_IsWrittenToNetscapeExtension()
    {
        var encoded = Encode(TwoSolidFrames(), new GifAnimationEncodeOptions { LoopCount = 3 });

        var marker = "NETSCAPE2.0"u8;
        var index = encoded.AsSpan().IndexOf(marker);
        Assert.True(index > 0, "未找到循环扩展");
        Assert.Equal(0x03, encoded[index + 11]); // 子块长度
        Assert.Equal(0x01, encoded[index + 12]); // 循环子块 ID
        Assert.Equal(3, encoded[index + 13]);
        Assert.Equal(0, encoded[index + 14]);
        Assert.Equal(0, encoded[index + 15]); // 子块终止
    }

    [Fact]
    public void SingleFrame_ProducesSingleFrameAnimation()
    {
        var encoded = Encode([TwoSolidFrames()[0]]);

        var frames = new List<AnimationFrame>();
        Assert.True(
            ImageCodec.TryEnumerateFrames(encoded, frames, out _, out var error, DecodeOptions.Default),
            error.ToString());
        Assert.Single(frames);
        AssertFrameColor(frames[0], 230, 20, 20);
    }

    [Fact]
    public void TransparentFrame_RoundTripsAsBinaryTransparency()
    {
        var rgba = Solid(Width, Height, 230, 20, 20);
        for (var y = 0; y < Height; y++)
        {
            for (var x = Width / 2; x < Width; x++) rgba[(y * Width + x) * 4 + 3] = 0;
        }

        var encoded = Encode([new AnimationFrame(rgba, 50, 0, 0, Width, Height)]);

        var frames = new List<AnimationFrame>();
        Assert.True(
            ImageCodec.TryEnumerateFrames(encoded, frames, out _, out var error, DecodeOptions.Default),
            error.ToString());
        Assert.Single(frames);

        var pixels = frames[0].Pixels.Span;
        Assert.Equal(255, pixels[3]); // 左半不透明
        var rightAlpha = pixels[(Height / 2 * Width + Width - 1) * 4 + 3];
        Assert.Equal(0, rightAlpha); // 右半透明
    }

    [Fact]
    public void Delay_IsRoundedToHundredthsOfSecond()
    {
        var encoded = Encode([new AnimationFrame(Solid(Width, Height, 10, 20, 30), 105, 0, 0, Width, Height)]);

        var frames = new List<AnimationFrame>();
        Assert.True(
            ImageCodec.TryEnumerateFrames(encoded, frames, out _, out var error, DecodeOptions.Default),
            error.ToString());
        // 105 ms → 11 cs → 110 ms（解码按 10 ms 步长回读）
        Assert.Equal(110, frames[0].DelayMilliseconds);
    }

    [Fact]
    public void DestinationTooSmall_ReportsRequiredLength()
    {
        var frames = TwoSolidFrames();
        var tooSmall = new byte[16];

        Assert.False(ImageCodec.TryEncodeGifFrames(frames, Width, Height, default, tooSmall, out var required, out var error));
        Assert.Equal(EncodeError.DestinationTooSmall, error);
        Assert.True(required > tooSmall.Length);
    }

    [Fact]
    public void EmptyFrames_ReturnsInvalidArgument()
    {
        Assert.False(
            ImageCodec.TryEncodeGifFrames([], Width, Height, default, new byte[1024], out _, out var error));
        Assert.Equal(EncodeError.InvalidArgument, error);
    }

    [Fact]
    public void FramePixelLengthMismatch_ReturnsInvalidArgument()
    {
        var wrong = new AnimationFrame(new byte[Width * Height * 4 - 4], 0, 0, 0, Width, Height);
        Assert.False(
            ImageCodec.TryEncodeGifFrames([wrong], Width, Height, default, new byte[4096], out _, out var error));
        Assert.Equal(EncodeError.InvalidArgument, error);
    }

    [Fact]
    public void InvalidCanvas_ReturnsDimensionTooLarge()
    {
        Assert.False(
            ImageCodec.TryEncodeGifFrames(TwoSolidFrames(), 0, Height, default, new byte[4096], out _, out var error));
        Assert.Equal(EncodeError.DimensionTooLarge, error);
    }

    [Fact]
    public void Encode_IsDeterministic()
    {
        Assert.Equal(Encode(TwoSolidFrames()), Encode(TwoSolidFrames()));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(10)]
    public void MaxEncodedSize_CoversActualOutput(int frameCount)
    {
        var frame = new AnimationFrame(Solid(Width, Height, 40, 80, 120), 100, 0, 0, Width, Height);
        var frames = new AnimationFrame[frameCount];
        Array.Fill(frames, frame);

        var bound = ImageCodec.GetMaxEncodedSizeGifFrames(Width, Height, frameCount);
        var destination = new byte[bound];
        Assert.True(
            ImageCodec.TryEncodeGifFrames(frames, Width, Height, default, destination, out var written, out var error),
            error.ToString());
        Assert.InRange(written, 1, bound);
    }
}
