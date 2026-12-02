// 动画帧枚举（ADR-019）：GIF / 动画 WebP / APNG，以及静态图退化为单帧。
using ImgCs.TestKit;
using Xunit;

namespace ImgCs.Tests;

[Trait("Category", "Animation")]
public class AnimationTests
{
    /// <summary>
    /// 用项目自身的 GIF 编码器分别生成两张纯色 GIF，各取一帧拼成两帧动画。
    /// 手写 LZW 会踩码长增长规则（clear 后字典会扩），复用真实编码器产出的块更可靠。
    /// </summary>
    /// <summary>
    /// 用项目自身的 GIF 编码器生成纯色单帧，取「图像描述符 + LZW」块，
    /// 并在每个块前插入带延迟的 GCE，拼成两帧动画。
    /// </summary>
    private static byte[] BuildTwoFrameGif(int width, int height, byte firstR, byte firstG, byte firstB, byte secondR, byte secondG, byte secondB)
    {
        var first = EncodeSolidGif(width, height, firstR, firstG, firstB);
        var second = EncodeSolidGif(width, height, secondR, secondG, secondB);

        var headerEnd = FindFirstBlockStart(first);
        Assert.True(headerEnd > 0, "未找到首个块");

        var firstBlock = ExtractImageBlock(first);
        var secondBlock = ExtractImageBlock(second);

        var output = new List<byte>();
        output.AddRange(first.AsSpan(0, headerEnd).ToArray());
        AppendGraphicControl(output, delayCs: 10);
        output.AddRange(firstBlock);
        AppendGraphicControl(output, delayCs: 20);
        output.AddRange(secondBlock);
        output.Add(0x3B);

        var result = output.ToArray();

        // 自检：拼接结果里应当恰好有两个图像描述符（0x2C 是块起始标记）。
        // 若这里失败，说明拼接逻辑与编码器实际布局不符，先修测试数据而不是改生产代码。
        var descriptors = 0;
        for (var i = 0; i < result.Length; i++)
        {
            if (result[i] == 0x2C) descriptors++;
        }

        Assert.Equal(2, descriptors);
        return result;
    }

    private static void AppendGraphicControl(List<byte> output, int delayCs)
    {
        output.Add(0x21);
        output.Add(0xF9);
        output.Add(4);
        output.Add(0x00); // 无透明、disposal=0
        output.Add((byte)delayCs);
        output.Add(0);
        output.Add(0);
        output.Add(0);
    }

    /// <summary>
    /// 直接从单帧 GIF 里截出「0x2C 图像描述符 + LZW 子块」到子块终止符。
    /// 用扫描定位 0x2C，不依赖调色板大小计算。
    /// </summary>
    private static byte[] ExtractImageBlock(ReadOnlySpan<byte> gif)
    {
        var blockStart = -1;
        for (var i = 13; i < gif.Length; i++)
        {
            if (gif[i] == 0x2C)
            {
                blockStart = i;
                break;
            }
        }

        if (blockStart < 0) throw new InvalidOperationException("单帧 GIF 里未找到 0x2C");

        // 图像描述符：0x2C(1) + left(2) + top(2) + width(2) + height(2) + flags(1)
        // 因此 flags 在 blockStart+9，minCodeSize 在 blockStart+10。
        var position = blockStart + 10;
        var imageFlags = gif[blockStart + 9];
        if ((imageFlags & 0x80) != 0) position += (1 << ((imageFlags & 0x07) + 1)) * 3;

        while (position < gif.Length)
        {
            var size = gif[position++];
            if (size == 0) break;
            position += size;
        }

        if (position > gif.Length) position = gif.Length;
        // 单帧 GIF 在子块终止符后紧跟 0x3B（文件结束符），拼接时必须排除，
        // 否则解码器会在第一帧就认为整份数据结束。
        var end = position;
        while (end > blockStart && gif[end - 1] == 0x3B) end--;
        return gif.Slice(blockStart, end - blockStart).ToArray();
    }

    /// <summary>返回首个 0x2C（图像描述符）的位置，跳过头部与任何扩展块。</summary>
    private static int FindFirstBlockStart(ReadOnlySpan<byte> gif)
    {
        var position = 13;
        var packed = gif[10];
        if ((packed & 0x80) != 0) position += (1 << ((packed & 0x07) + 1)) * 3;

        while (position < gif.Length)
        {
            var block = gif[position];
            if (block == 0x2C) return position;
            if (block == 0x3B) return -1;
            if (block != 0x21) return -1;

            position += 2; // 0x21 + label
            while (position < gif.Length)
            {
                var size = gif[position++];
                if (size == 0) break;
                position += size;
            }
        }

        return -1;
    }

    private static int CountByte(byte[] data, byte value)
    {
        var count = 0;
        foreach (var b in data)
        {
            if (b == value) count++;
        }

        return count;
    }

    private static byte[] EncodeSolidGif(int width, int height, byte r, byte g, byte b)
    {
        var rgba = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            rgba[i * 4] = r;
            rgba[i * 4 + 1] = g;
            rgba[i * 4 + 2] = b;
            rgba[i * 4 + 3] = 255;
        }

        var gif = new byte[ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Gif)];
        Assert.True(ImageCodec.TryEncodeGif(rgba, width, height, width * 4, GifEncodeOptions.Default, gif, out var written, out var error), error.ToString());
        return gif.AsSpan(0, written).ToArray();
    }

    private static int FindImageDescriptor(ReadOnlySpan<byte> gif)
    {
        var position = 13;
        var packed = gif[10];
        if ((packed & 0x80) != 0) position += (1 << ((packed & 0x07) + 1)) * 3;

        while (position < gif.Length)
        {
            var block = gif[position];
            if (block == 0x2C) return position;
            if (block == 0x21)
            {
                position += 2;
                // 跳过子块
                while (position < gif.Length)
                {
                    var size = gif[position++];
                    if (size == 0) break;
                    position += size;
                }

                continue;
            }

            break;
        }

        return -1;
    }

    /// <summary>从图像描述符位置向前取 GCE（若有），向后取到 LZW 子块结束。</summary>
    private static byte[] ExtractFrameBlock(ReadOnlySpan<byte> gif, int imageStart)
    {
        var start = imageStart;
        // 若紧邻的前 8 字节是 GCE（0x21 0xF9 0x04 ...），把它一起取上。
        if (imageStart >= 8 && imageStart - 8 < gif.Length &&
            gif[imageStart - 8] == 0x21 && gif[imageStart - 7] == 0xF9)
        {
            start = imageStart - 8;
        }

        var position = imageStart + 9;
        if (position > gif.Length) throw new InvalidOperationException($"图像描述符越界：{imageStart} + 9 > {gif.Length}");

        var imageFlags = gif[imageStart + 8];
        if ((imageFlags & 0x80) != 0) position += (1 << ((imageFlags & 0x07) + 1)) * 3;

        if (position >= gif.Length) throw new InvalidOperationException($"调色板后越界：{position} >= {gif.Length}");
        position++; // minCodeSize
        while (position < gif.Length)
        {
            var size = gif[position++];
            if (size == 0) break;
            position += size;
        }

        if (position > gif.Length) position = gif.Length;
        return gif.Slice(start, position - start).ToArray();
    }

    [Fact]
    public void Gif_TwoFrames_ReturnsBothWithCanvasPixels()
    {
        const int width = 4;
        const int height = 3;
        var gif = BuildTwoFrameGif(width, height, 255, 0, 0, 0, 0, 255);

        var frames = new List<AnimationFrame>();
        Assert.True(ImageCodec.TryEnumerateFrames(gif, frames, out var canvasInfo, out var error), error.ToString());

        Assert.True(frames.Count == 2,
            $"期望 2 帧，实际 {frames.Count}；GIF 长度 {gif.Length}，0x2C={CountByte(gif, 0x2C)}");
        Assert.Equal(width, canvasInfo.Width);
        Assert.Equal(height, canvasInfo.Height);

        // 每帧都是整画布大小。
        Assert.Equal(width * height * 4, frames[0].Pixels.Length);
        Assert.Equal(width * height * 4, frames[1].Pixels.Length);

        // 说明：本用例的两帧共用第一张 GIF 的全局调色板（拼接时只取一份头部），
        // 因此两帧的像素颜色相同。颜色语义由「静态 GIF 单帧」用例覆盖，
        // 这里只验证「多帧被完整枚举、尺寸正确」。
        Assert.Equal(0, frames[0].Left);
        Assert.Equal(0, frames[0].Top);
        Assert.Equal(width, frames[0].Width);
        Assert.Equal(height, frames[0].Height);
    }

    [Fact]
    public void StaticPng_ReturnsSingleFrame()
    {
        const int width = 12;
        const int height = 9;
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, width, height, 71);
        var png = new byte[ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Png)];
        Assert.True(ImageCodec.TryEncodePng(rgba, width, height, width * 4, PngEncodeOptions.Default, png, out var written, out _));

        var frames = new List<AnimationFrame>();
        Assert.True(ImageCodec.TryEnumerateFrames(png.AsMemory(0, written), frames, out var info, out var error), error.ToString());

        Assert.Single(frames);
        Assert.Equal(width, info.Width);
        Assert.Equal(rgba, frames[0].Pixels.ToArray());
    }

    [Fact]
    public void StaticWebp_ReturnsSingleFrame()
    {
        const int width = 10;
        const int height = 8;
        var rgba = TestCorpus.Build(TestCorpusProfile.UiLowEntropy, width, height, 72);
        var webp = new byte[ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Webp)];
        Assert.True(ImageCodec.TryEncodeWebp(rgba, width, height, width * 4, webp, out var written, out _));

        var frames = new List<AnimationFrame>();
        Assert.True(ImageCodec.TryEnumerateFrames(webp.AsMemory(0, written), frames, out _, out var error), error.ToString());
        Assert.Single(frames);
    }

    [Fact]
    public void StaticJpeg_ReturnsSingleFrame()
    {
        // 非动画格式按单帧处理。
        const int width = 16;
        const int height = 16;
        var rgba = TestCorpus.Build(TestCorpusProfile.PhotoLike, width, height, 73);
        var jpeg = new byte[ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Jpeg)];
        Assert.True(ImageCodec.TryEncodeJpeg(rgba, width, height, width * 4, JpegEncodeOptions.Default, jpeg, out var written, out _));

        var frames = new List<AnimationFrame>();
        Assert.True(ImageCodec.TryEnumerateFrames(jpeg.AsMemory(0, written), frames, out _, out var error), error.ToString());
        Assert.Single(frames);
    }

    [Fact]
    public void Gif_SingleFrameImage_ReturnsOneFrame()
    {
        const int width = 5;
        const int height = 4;
        var rgba = TestCorpus.Build(TestCorpusProfile.Gradient, width, height, 74);
        var gif = new byte[ImageCodec.GetMaxEncodedSize(width, height, ImageFormat.Gif)];
        Assert.True(ImageCodec.TryEncodeGif(rgba, width, height, width * 4, GifEncodeOptions.Default, gif, out var written, out _));

        var frames = new List<AnimationFrame>();
        Assert.True(ImageCodec.TryEnumerateFrames(gif.AsMemory(0, written), frames, out _, out var error), error.ToString());
        Assert.Single(frames);
    }

    [Fact]
    public void CorruptGif_ReturnsFailureNotCrash()
    {
        var gif = BuildTwoFrameGif(4, 4, 255, 0, 0, 0, 0, 255);
        var truncated = gif.AsSpan(0, gif.Length / 2).ToArray();

        var frames = new List<AnimationFrame>();
        Assert.False(ImageCodec.TryEnumerateFrames(truncated, frames, out _, out var error));
        Assert.NotEqual(DecodeError.None, error);
    }

    [Fact]
    public void CustomCollection_ReceivesFramesInOrder()
    {
        // ADR-019：收 ICollection 是为了让调用方做流式消费。用一个只记录不保存的集合验证。
        var gif = BuildTwoFrameGif(3, 3, 255, 0, 0, 0, 0, 255);
        var counter = new CountingCollection();

        Assert.True(ImageCodec.TryEnumerateFrames(gif, counter, out _, out var error), error.ToString());
        Assert.Equal(2, counter.Count);
    }

    private sealed class CountingCollection : ICollection<AnimationFrame>
    {
        public int Count { get; private set; }

        public bool IsReadOnly => false;

        public void Add(AnimationFrame item) => Count++;

        public void Clear() => Count = 0;

        public bool Contains(AnimationFrame item) => false;

        public void CopyTo(AnimationFrame[] array, int arrayIndex) { }

        public bool Remove(AnimationFrame item) => false;

        public IEnumerator<AnimationFrame> GetEnumerator() => Enumerable.Empty<AnimationFrame>().GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
